#!/usr/bin/env python3
"""Translates ROS 2 and Nav2 into the MQTT contract. Knows nothing about incidents."""
import math
import os
import signal
import sys
import time
import uuid
from pathlib import Path

import paho.mqtt.client as mqtt
import rclpy
import yaml
from action_msgs.msg import GoalStatusArray
from action_msgs.srv import CancelGoal
from nav2_msgs.action import ComputePathToPose, FollowPath, NavigateToPose
from nav_msgs.msg import Odometry
from rcl_interfaces.msg import ParameterEvent, SetParametersResult
from rcl_interfaces.srv import GetParameters
from rclpy.node import Node
from rclpy.parameter import parameter_value_to_python
from rclpy.qos import DurabilityPolicy, QoSProfile, qos_profile_sensor_data
from rclpy.time import Time
from sensor_msgs.msg import LaserScan
from tf2_ros import Buffer, TransformListener

from contract import CHANNELS, encode, envelope, topic
from logic import (Battery, InputLost, Inputs, MissionTracker, Odometer, abort_reason, config_payload,
                   near_obstacle_ratio)

READY_FILE = Path("/tmp/ready")
ACTION = "/navigate_to_pose/_action"
ODOMETRY, SCAN, POSE, CONFIG = "/odom", "/scan", "the transform from map to base_link", "the Nav2 parameters"
ERROR_NAMES = {
    getattr(action.Result, name): name
    for action in (ComputePathToPose, FollowPath)
    for name in ("INVALID_PLANNER", "START_OUTSIDE_MAP", "GOAL_OUTSIDE_MAP", "START_OCCUPIED", "GOAL_OCCUPIED",
                 "TIMEOUT", "NO_VALID_PATH", "TF_ERROR", "INVALID_CONTROLLER", "INVALID_PATH", "PATIENCE_EXCEEDED",
                 "FAILED_TO_MAKE_PROGRESS", "NO_VALID_CONTROL", "CONTROLLER_TIMED_OUT")
    if hasattr(action.Result, name)
}


class Publisher:
    """MQTT side: validates, publishes, and announces whether the robot is online."""

    def __init__(self, robot_id, host, port):
        self._robot_id = robot_id
        self._client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"bridge-{robot_id}")
        self._client.on_pre_connect = lambda *_: self._renew_will()
        self._client.on_connect = lambda *_: self._announce("online")
        self._client.connect_async(host, port, keepalive=5)

    def start(self):
        """Connecting announces the robot as online. What was published before this is sent then."""
        self._client.loop_start()

    def _status(self, status):
        return encode("status", envelope(self._robot_id, "status", {"status": status}))

    def _renew_will(self):
        # One per connection: the API would ignore a second "offline" with the same messageId.
        self._client.will_set(topic(self._robot_id, "status"), self._status("offline"), *CHANNELS["status"])

    def _announce(self, status):
        return self._client.publish(topic(self._robot_id, "status"), self._status(status), *CHANNELS["status"])

    def publish(self, channel, message_type, payload):
        message = encode(channel, envelope(self._robot_id, message_type, payload))
        self._client.publish(topic(self._robot_id, channel), message, *CHANNELS[channel])

    def close(self):
        # A clean disconnect does not trigger the Last Will.
        if self._client.is_connected():
            self._announce("offline").wait_for_publish(2)
        self._client.disconnect()
        self._client.loop_stop()


class Bridge(Node):
    def __init__(self, config, publisher):
        super().__init__("bridge")
        self.publisher, self.near_limit = publisher, config["nearObstacleMeters"]
        battery = config["battery"]
        self.battery = Battery(battery["initialPercent"], battery["idleDrainPerSecond"],
                               battery["movingDrainPerSecond"], battery["depletedAtPercent"])
        self.odometer, self.missions = Odometer(config["odometerStepMeters"]), MissionTracker()
        self.speed = self.near = self.depleted_mission = None
        self.recovering = {}
        self.inputs = Inputs((ODOMETRY, SCAN, POSE, CONFIG), config["startTimeoutSeconds"],
                             config["inputTimeoutSeconds"], time.monotonic())
        self.pose_stamp, self.started = None, False

        self.tf = Buffer()
        self.listener = TransformListener(self.tf, self)
        self.create_subscription(Odometry, ODOMETRY, self.on_odometry, qos_profile_sensor_data)
        self.create_subscription(LaserScan, SCAN, self.on_scan, qos_profile_sensor_data)
        latched = QoSProfile(depth=1, durability=DurabilityPolicy.TRANSIENT_LOCAL)
        self.create_subscription(GoalStatusArray, f"{ACTION}/status", self.on_missions, latched)
        for action in config["recoveryActions"]:
            self.create_subscription(GoalStatusArray, f"/{action}/_action/status",
                                     lambda message, name=action: self.on_recovery(name, message), latched)
        self.results = self.create_client(NavigateToPose.Impl.GetResultService, f"{ACTION}/get_result")
        self.cancel = self.create_client(CancelGoal, f"{ACTION}/cancel_goal")

        self.observed, self.values, self.published_config = config["observedConfig"], {}, None
        self.parameter_clients = {node: self.create_client(GetParameters, f"{node}/get_parameters")
                                  for node, _ in self.observed.values()}
        self.create_subscription(ParameterEvent, "/parameter_events", self.on_parameter_event, 100)
        self.config_timer = self.create_timer(1.0, self.read_initial_config)

        # Lets scripts/fault change the simulated level.
        self.declare_parameter("battery_percent", self.battery.level)
        self.add_on_set_parameters_callback(self.on_set_parameters)
        self.create_timer(1.0, self.on_second)

    # Sensors

    def on_odometry(self, message):
        self.inputs.clock(Time.from_msg(message.header.stamp).nanoseconds / 1e9)
        self.inputs.seen(ODOMETRY, time.monotonic())
        position = message.pose.pose.position
        self.odometer.update(position.x, position.y, any(self.recovering.values()))
        self.speed = message.twist.twist.linear.x

    def on_scan(self, message):
        self.inputs.seen(SCAN, time.monotonic())
        self.near = near_obstacle_ratio(message.ranges, message.range_min, self.near_limit)

    def on_second(self):
        latest = None
        if self.tf.can_transform("map", "base_link", Time()):
            latest = self.tf.lookup_transform("map", "base_link", Time())
            if latest.header.stamp != self.pose_stamp:  # TF keeps answering with the last one it accepted.
                self.pose_stamp = latest.header.stamp
                self.inputs.seen(POSE, time.monotonic())
        if not self.inputs.ready(time.monotonic()):
            return
        if not self.started:
            self.started = True
            self.publisher.start()
        self.battery.tick(1.0, moving=abs(self.speed) > 0.01)
        self.check_battery()
        transform = latest.transform
        self.publisher.publish("telemetry", "telemetry", {
            "pose": {"x": round(transform.translation.x, 3), "y": round(transform.translation.y, 3),
                     "yaw": round(2 * math.atan2(transform.rotation.z, transform.rotation.w), 3)},
            "odometer": round(self.odometer.total, 3),
            "linearSpeed": round(self.speed, 3),
            "batteryPercent": round(self.battery.level, 2),
            "nearObstacleRatio": round(self.near, 3),
            "missionId": self.missions.active,
        })
        READY_FILE.touch()

    # Missions

    def on_recovery(self, name, message):
        self.recovering[name] = any(goal.status in (2, 3) for goal in message.status_list)

    def on_missions(self, message):
        goals = [(str(uuid.UUID(bytes=bytes(goal.goal_info.goal_id.uuid))), goal.status)
                 for goal in message.status_list]
        for mission, change in self.missions.update(goals):
            self.get_logger().info(f"mission {mission} {change}")
            if change == "aborted":
                self.report_abort(mission)
            elif change != "canceled":  # The contract has no event for it: missionId just becomes null.
                self.publisher.publish("events", f"mission_{change}", {"missionId": mission})
        self.check_battery()

    def report_abort(self, mission):
        request = NavigateToPose.Impl.GetResultService.Request()
        request.goal_id.uuid = list(uuid.UUID(mission).bytes)

        def publish(future):
            result = future.result().result
            reason = abort_reason(result.error_code, getattr(result, "error_msg", ""), ERROR_NAMES)
            self.publisher.publish("events", "mission_aborted", {"missionId": mission, "reason": reason})

        self.results.call_async(request).add_done_callback(publish)

    def check_battery(self):
        mission = self.missions.active
        if self.battery.depleted and mission and mission != self.depleted_mission:
            self.depleted_mission = mission
            self.publisher.publish("events", "battery_depleted", {"missionId": mission})
            self.cancel.call_async(CancelGoal.Request())  # An empty request cancels every goal.

    def on_set_parameters(self, parameters):
        for parameter in parameters:
            if parameter.name == "battery_percent":
                if not 0.0 <= parameter.value <= 100.0:
                    return SetParametersResult(successful=False, reason="must be between 0 and 100")
                self.battery.level = parameter.value
        self.check_battery()
        return SetParametersResult(successful=True)

    # Configuration

    def read_initial_config(self):
        """Repeats until every node has answered; from then on parameter events are enough."""
        if len(self.values) == len(self.observed):
            self.config_timer.cancel()
            return
        for node, client in self.parameter_clients.items():
            if client.service_is_ready():
                keys = [(key, name) for key, (owner, name) in self.observed.items() if owner == node]
                future = client.call_async(GetParameters.Request(names=[name for _, name in keys]))
                future.add_done_callback(lambda done, keys=keys: self.on_config(
                    {key: value for (key, _), value in zip(keys, done.result().values)}))

    def on_parameter_event(self, message):
        changed = {parameter.name: parameter.value for parameter in message.changed_parameters}
        self.on_config({key: changed[name] for key, (node, name) in self.observed.items()
                        if node == message.node and name in changed})

    def on_config(self, values):
        values = {key: parameter_value_to_python(value) for key, value in values.items()}
        self.values.update({key: value for key, value in values.items() if value is not None})
        if len(self.values) == len(self.observed) and self.values != self.published_config:
            self.published_config = dict(self.values)
            self.publisher.publish("config", "config", config_payload(self.values))
            self.inputs.seen(CONFIG, math.inf)  # Sent only when it changes: silence is normal.


def main():
    config = yaml.safe_load((Path(__file__).parent / "config.yaml").read_text("utf-8"))
    READY_FILE.unlink(missing_ok=True)
    rclpy.init()
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    publisher = Publisher(os.environ["ROBOT_ID"], os.environ["MQTT_HOST"], int(os.environ.get("MQTT_PORT", 1883)))
    try:
        rclpy.spin(Bridge(config, publisher))
    except InputLost as problem:
        sys.exit(f"bridge failed: {problem}")
    except (KeyboardInterrupt, rclpy.executors.ExternalShutdownException):
        pass
    finally:
        publisher.close()


if __name__ == "__main__":
    main()
