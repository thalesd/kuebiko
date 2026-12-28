#!/usr/bin/env python3
"""M0 experiment: run one mission, optionally cause a fault midway, print what was measured.

last_move_s and still_rule_s are pairs: from the map pose (localization) and from odometry.
"""
import argparse
import json
import math
import subprocess
import sys
import time

import rclpy
from action_msgs.msg import GoalStatus
from lifecycle_msgs.srv import GetState
from nav2_msgs.action import NavigateToPose
from rclpy.action import ActionClient
from rclpy.node import Node
from rclpy.qos import qos_profile_sensor_data
from rclpy.time import Time
from sensor_msgs.msg import LaserScan
from tf2_ros import Buffer, TransformListener

STATUS = {GoalStatus.STATUS_SUCCEEDED: "succeeded", GoalStatus.STATUS_ABORTED: "aborted",
          GoalStatus.STATUS_CANCELED: "canceled"}
NEAR, STILL_DISTANCE, STILL_SECONDS = 1.0, 0.10, 15.0


def motion(track):
    """When the robot last moved, and when the "no movement" rule of the spec first applies."""
    last = track[-1][1]
    moving = [t for t, p in track if math.dist(p, last) >= STILL_DISTANCE]
    still = None
    for i, (now, here) in enumerate(track):
        window = [p for t, p in track[:i + 1] if t >= now - STILL_SECONDS]
        if now >= STILL_SECONDS and max(math.dist(p, here) for p in window) < STILL_DISTANCE:
            still = now
            break
    return moving[-1] if moving else 0.0, still


class Probe(Node):
    def __init__(self):
        super().__init__("m0_probe")
        self.tf = Buffer()
        self.listener = TransformListener(self.tf, self)
        self.near, self.recoveries = None, 0
        self.create_subscription(LaserScan, "/scan", self.on_scan, qos_profile_sensor_data)
        self.nav = ActionClient(self, NavigateToPose, "navigate_to_pose")

    def on_scan(self, scan):
        hits = [r for r in scan.ranges if math.isfinite(r) and scan.range_min <= r <= scan.range_max]
        far = sum(1 for r in scan.ranges if r == math.inf)
        near = sum(1 for r in hits if r < NEAR)
        self.near = (near / len(hits) if hits else 0.0,
                     near / (len(hits) + far) if hits or far else 0.0)

    def on_feedback(self, message):
        self.recoveries = message.feedback.number_of_recoveries

    def pose(self, frame="map"):
        if not self.tf.can_transform(frame, "base_link", Time()):
            return None
        t = self.tf.lookup_transform(frame, "base_link", Time()).transform.translation
        return t.x, t.y

    def until(self, future, timeout):
        rclpy.spin_until_future_complete(self, future, timeout_sec=timeout)
        return future.result()

    def wait_ready(self, timeout):
        deadline = time.monotonic() + timeout
        client = self.create_client(GetState, "/bt_navigator/get_state")
        while time.monotonic() < deadline:
            if client.service_is_ready():
                state = self.until(client.call_async(GetState.Request()), 2)
                if state and state.current_state.label == "active" and self.pose() and self.near:
                    return
            end = time.monotonic() + 1
            while time.monotonic() < end:
                rclpy.spin_once(self, timeout_sec=0.1)
        sys.exit(f"not ready: scan={self.near is not None} pose={self.pose()}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("goal", nargs=2, type=float, metavar=("X", "Y"))
    parser.add_argument("--fault", default="", help="arguments for fault.py, as one string")
    parser.add_argument("--after", type=float, default=0.5, help="metres driven before the fault")
    parser.add_argument("--timeout", type=float, default=180)
    parser.add_argument("--trace", action="store_true", help="also print one line per second")
    args = parser.parse_args()
    rclpy.init()
    node = Probe()
    node.wait_ready(120)

    goal = NavigateToPose.Goal()
    goal.pose.header.frame_id = "map"
    goal.pose.pose.position.x, goal.pose.pose.position.y = args.goal
    goal.pose.pose.orientation.w = 1.0
    if not node.nav.wait_for_server(timeout_sec=10):
        sys.exit("navigate_to_pose is not available")
    handle = node.until(node.nav.send_goal_async(goal, feedback_callback=node.on_feedback), 10)
    if not handle or not handle.accepted:
        sys.exit("goal rejected")
    result = handle.get_result_async()

    start = time.monotonic()
    samples, odometry, fault, fault_at, next_trace = [], [], None, None, 0
    origin = node.pose()
    while not result.done() and time.monotonic() - start < args.timeout:
        tick = time.monotonic() + 0.2
        while time.monotonic() < tick:
            rclpy.spin_once(node, timeout_sec=0.05)
        now, here = time.monotonic() - start, node.pose()
        samples.append((now, here, node.near))
        odometry.append((now, node.pose("odom")))
        if args.fault and fault is None and math.dist(origin, here) >= args.after:
            fault = subprocess.Popen([sys.executable, __file__.replace("probe.py", "fault.py"), *args.fault.split()])
        if fault and fault_at is None and fault.poll() is not None:
            if fault.returncode:
                sys.exit("fault injection failed")
            fault_at = now
        if args.trace and now >= next_trace:
            print(f"{now:6.1f}s x={here[0]:.2f} y={here[1]:.2f} near={node.near[0]:.2f}/{node.near[1]:.2f} "
                  f"recoveries={node.recoveries}", flush=True)
            next_trace = now + 1

    end = time.monotonic() - start
    outcome = STATUS.get(result.result().status, "other") if result.done() else "timeout"
    last = samples[-1][1]
    map_move, map_still = motion([(t, p) for t, p, _ in samples])
    odom_move, odom_still = motion(odometry)
    before = [n for t, _, n in samples if fault_at is None or t < fault_at]
    rounded = lambda value: None if value is None else round(value, 2)
    print(json.dumps({
        "fault": args.fault or "none", "outcome": outcome, "ended_s": rounded(end),
        "fault_s": rounded(fault_at), "last_move_s": [rounded(map_move), rounded(odom_move)],
        "still_rule_s": [rounded(map_still), rounded(odom_still)], "recoveries": node.recoveries,
        "error_code": result.result().result.error_code if result.done() else None,
        "error_msg": getattr(result.result().result, "error_msg", None) if result.done() else None,
        "near_end_hits": rounded(samples[-1][2][0]), "near_end_all": rounded(samples[-1][2][1]),
        "near_max_before_hits": rounded(max(n[0] for n in before)),
        "near_max_before_all": rounded(max(n[1] for n in before)),
        "end_pose": [rounded(v) for v in last]}))
    if not result.done():
        node.until(handle.cancel_goal_async(), 5)


if __name__ == "__main__":
    main()
