#!/usr/bin/env bash
# Start Gazebo and Nav2 with the robot already localized.
# Without an initial pose Nav2 aborts its own startup after 60 s and never retries.
source /opt/ros/jazzy/setup.bash
set -euo pipefail

python3 - <<'PYTHON'
import yaml

with open("/opt/ros/jazzy/share/nav2_bringup/params/nav2_params.yaml") as source:
    params = yaml.safe_load(source)
# Where tb3_simulation_launch.py spawns the robot.
params["amcl"]["ros__parameters"].update(
    set_initial_pose=True, initial_pose={"x": -2.0, "y": -0.5, "z": 0.0, "yaw": 0.0})
with open("/tmp/nav2_params.yaml", "w") as target:
    yaml.safe_dump(params, target)
PYTHON

exec ros2 launch nav2_bringup tb3_simulation_launch.py \
  headless:=True use_rviz:=False params_file:=/tmp/nav2_params.yaml
