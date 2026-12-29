#!/usr/bin/env python3
"""Cause or undo a fault in the running simulation. Usage: fault.py <fault> <on|off>"""
import argparse
import json
import math
import re
import sys
import time
from datetime import datetime, timezone

import rclpy
from gz.msgs10.boolean_pb2 import Boolean
from gz.msgs10.entity_factory_pb2 import EntityFactory
from gz.msgs10.entity_pb2 import Entity
from gz.transport13 import Node as GzNode
from rcl_interfaces.msg import Parameter, ParameterType, ParameterValue
from rcl_interfaces.srv import SetParameters
from rclpy.node import Node
from rclpy.time import Time
from tf2_ros import Buffer, TransformListener

CAGE = "fault_cage"
COSTMAPS = ("/local_costmap/local_costmap", "/global_costmap/global_costmap")
DEFAULT_RADIUS = 0.22
DEPLETED_PERCENT = 3.0


def cage_sdf(distance, thickness=0.05, height=0.5, sides=8):
    """Ring of boxes whose inner faces are `distance` metres from the centre.

    Eight sides and not four: the corners of a square large enough to make the planner
    fail are more than 1 m away, which lowers nearObstacleRatio towards its 0.8 limit.
    """
    length = 2 * (distance + thickness) * math.tan(math.pi / sides)
    box = f"<geometry><box><size>{thickness} {length} {height}</size></box></geometry>"
    links = ""
    for i in range(sides):
        angle, middle = 2 * math.pi * i / sides, distance + thickness / 2
        x, y = middle * math.cos(angle), middle * math.sin(angle)
        links += (f"<link name='wall_{i}'><pose>{x} {y} {height / 2} 0 0 {angle}</pose>"
                  f"<collision name='c'>{box}</collision><visual name='v'>{box}</visual></link>")
    return f"<sdf version='1.9'><model name='{CAGE}'><static>true</static>{links}</model></sdf>"


def gz(service, request):
    # In-process on purpose: the `gz` command takes seconds to start and the robot keeps moving.
    called, reply = GzNode().request(service, request, type(request), Boolean, 5000)
    if not (called and reply.data):
        raise RuntimeError(f"{service} failed")


def now():
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def world_name():
    for service in GzNode().service_list():
        if match := re.fullmatch(r"/world/([^/]+)/create", service):
            return match.group(1)
    raise RuntimeError("no Gazebo world is running")


class Faults(Node):
    def __init__(self):
        super().__init__("fault_injector")
        self.at = self.confirmed_at = None  # Just before the first change, and after the last one took effect.
        self.tf = Buffer()
        self.listener = TransformListener(self.tf, self)

    def call(self, service_type, name, request):
        client = self.create_client(service_type, name)
        if not client.wait_for_service(timeout_sec=10):
            raise RuntimeError(f"{name} is not available")
        future = client.call_async(request)
        rclpy.spin_until_future_complete(self, future, timeout_sec=10)
        if future.result() is None:
            raise RuntimeError(f"{name} did not answer")
        return future.result()

    def robot_pose(self):
        # Transforms queue up while this node is not spinning: drain them or the pose is an old one.
        start = time.monotonic()
        while time.monotonic() < start + 10:
            rclpy.spin_once(self, timeout_sec=0.1)
            if time.monotonic() < start + 0.5:
                continue
            if self.tf.can_transform("map", "base_link", Time()):
                t = self.tf.lookup_transform("map", "base_link", Time()).transform
                yaw = 2 * math.atan2(t.rotation.z, t.rotation.w)
                return t.translation.x, t.translation.y, yaw
        raise RuntimeError("no map -> base_link transform")

    def obstacle(self, on, distance):
        world = world_name()
        if on:
            request = EntityFactory(sdf=cage_sdf(distance))
            x, y, yaw = self.robot_pose()
            request.pose.position.x, request.pose.position.y = x, y
            request.pose.orientation.z, request.pose.orientation.w = math.sin(yaw / 2), math.cos(yaw / 2)
            self.at = now()
            gz(f"/world/{world}/create/blocking", request)
            self.confirmed_at = now()
            time.sleep(1)
            drift = math.dist((x, y), self.robot_pose()[:2])
            print(f"robot is {drift:.2f} m from the centre of the boxes")
        else:
            self.at = now()
            gz(f"/world/{world}/remove/blocking", Entity(name=CAGE, type=Entity.MODEL))
            self.confirmed_at = now()

    def config(self, on, radius):
        value = ParameterValue(type=ParameterType.PARAMETER_DOUBLE,
                               double_value=radius if on else DEFAULT_RADIUS)
        for costmap in COSTMAPS:
            self.set_parameter(costmap, "robot_radius", value)

    def set_parameter(self, node, name, value):
        request = SetParameters.Request(parameters=[Parameter(name=name, value=value)])
        self.at = self.at or now()
        result = self.call(SetParameters, f"{node}/set_parameters", request).results[0]
        if not result.successful:
            raise RuntimeError(f"{node}: {result.reason}")
        self.confirmed_at = now()

    def battery(self, on):
        """The bridge simulates the battery and cancels the mission when it runs out."""
        value = ParameterValue(type=ParameterType.PARAMETER_DOUBLE, double_value=DEPLETED_PERCENT if on else 100.0)
        self.set_parameter("/bridge", "battery_percent", value)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fault", choices=["battery", "obstacle", "config"])
    parser.add_argument("state", choices=["on", "off"])
    parser.add_argument("--distance", type=float, default=0.6, help="obstacle: robot to boxes, m")
    parser.add_argument("--radius", type=float, default=1.0, help="config: robot_radius, m")
    args = parser.parse_args()
    rclpy.init()
    node, on = Faults(), args.state == "on"
    try:
        if args.fault == "obstacle":
            node.obstacle(on, args.distance)
        elif args.fault == "config":
            node.config(on, args.radius)
        else:
            node.battery(on)
    except RuntimeError as error:
        sys.exit(f"fault: {error}")
    parameters = {"obstacle": {"distanceMeters": args.distance}, "config": {"robotRadiusMeters": args.radius},
                  "battery": {"batteryPercent": DEPLETED_PERCENT}}[args.fault]
    print(json.dumps({"fault": args.fault, "state": args.state, "at": node.at, "confirmedAt": node.confirmed_at,
                      "parameters": parameters if on else {}}))


if __name__ == "__main__":
    main()
