#!/usr/bin/env python3
"""Describes a recording: true cause, when it was caused, versions and configuration.

manifest.py setup                 print versions and every Nav2 parameter of the running simulator
manifest.py write <name> <out>    read that line, then what probe.py and fault.py printed, from stdin
"""
import json
import subprocess
import sys
from pathlib import Path

import yaml

PACKAGES = ("ros-jazzy-navigation2", "ros-jazzy-nav2-bringup", "ros-jazzy-nav2-minimal-tb3-sim", "ros-jazzy-ros-gz-sim",
            "ros-jazzy-gz-sim-vendor", "ros-jazzy-rclpy", "ros-jazzy-rmw-cyclonedds-cpp",
            "ros-jazzy-rosbag2-storage-mcap")
# The names that the diagnosis uses (section 6 of the spec).
CAUSES = {"battery": "battery_depleted", "obstacle": "obstacle", "config": "configuration"}
NODES = ("/amcl", "/map_server", "/behavior_server", "/bt_navigator", "/collision_monitor", "/controller_server",
         "/planner_server", "/smoother_server", "/velocity_smoother", "/local_costmap/local_costmap",
         "/global_costmap/global_costmap", "/bridge")


def setup():
    import rclpy
    from rcl_interfaces.srv import GetParameters, ListParameters
    from rclpy.parameter import parameter_value_to_python

    rclpy.init()
    node = rclpy.create_node("manifest")

    def call(service_type, name, request):
        client = node.create_client(service_type, name)
        if not client.wait_for_service(timeout_sec=10):
            sys.exit(f"{name} is not available")
        future = client.call_async(request)
        rclpy.spin_until_future_complete(node, future, timeout_sec=10)
        return future.result()

    configuration = {}
    for owner in NODES:
        names = sorted(call(ListParameters, f"{owner}/list_parameters", ListParameters.Request()).result.names)
        values = call(GetParameters, f"{owner}/get_parameters", GetParameters.Request(names=names)).values
        configuration[owner] = {name: parameter_value_to_python(value) for name, value in zip(names, values)}
    installed = subprocess.run(["dpkg-query", "-W", "-f", "${Package} ${Version}\n", *PACKAGES],
                               capture_output=True, text=True, check=True).stdout
    print(json.dumps({"versions": {"rosDistro": "jazzy", "packages": dict(l.split() for l in installed.splitlines())},
                      "configuration": configuration}, default=list))


def write(name, out, project):
    first, *events = [json.loads(line) for line in sys.stdin if line.startswith("{")]
    counts = {t["topic_metadata"]["name"]: t["message_count"] for t in yaml.safe_load(
        (out / "bag/metadata.yaml").read_text())["rosbag2_bagfile_information"]["topics_with_message_count"]}
    required = yaml.safe_load((Path(__file__).parent / "bag_topics.yaml").read_text())["required"]
    if missing := [topic for topic in required if not counts.get(topic)]:
        sys.exit(f"the bag has no message on {', '.join(missing)}")

    changes = [event for event in events if "state" in event]
    on = next((c for c in changes if c["state"] == "on"), None)
    off = next((c for c in changes if c["state"] == "off"), None)
    if (name == "normal") != (on is None):
        sys.exit("the fault that was caused does not match the recording")
    manifest = {
        "schemaVersion": 1,
        "recording": name,
        "fault": on and {"cause": CAUSES[on["fault"]], "causedAt": on["at"], "confirmedAt": on["confirmedAt"],
                         "undoneAt": off["at"], "parameters": on["parameters"]},
        "missions": [{"outcome": e["outcome"], "errorCode": e["error_code"], "recoveries": e["recoveries"]}
                     for e in events if "outcome" in e],
        "versions": {**json.loads(project), **first["versions"]},
        "configuration": first["configuration"],
    }
    (out / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")


if __name__ == "__main__":
    if sys.argv[1] == "setup":
        setup()
    else:
        write(sys.argv[2], Path(sys.argv[3]), sys.argv[4])
