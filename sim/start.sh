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
# The default is 20 ms: on a busy machine Nav2 misses it and aborts a healthy mission.
params["bt_navigator"]["ros__parameters"]["default_server_timeout"] = 1000
with open("/tmp/nav2_params.yaml", "w") as target:
    yaml.safe_dump(params, target)
PYTHON

arguments=(headless:=True use_rviz:=False)
if [ "${GUI:-}" = 1 ]; then # Both views on the whole room, seen from above.
  python3 - <<'PYTHON'
import yaml

with open("/opt/ros/jazzy/share/nav2_bringup/rviz/nav2_default_view.rviz") as source:
    config = yaml.safe_load(source)
config["Panels"] = []
config["Window Geometry"] = {"Width": 900, "Height": 850}
config["Visualization Manager"]["Views"]["Current"].update({"Scale": 125, "X": 0, "Y": 0})
with open("/tmp/kuebiko.rviz", "w") as target:
    yaml.safe_dump(config, target)
PYTHON
  arguments=(headless:=False use_rviz:=True rviz_config_file:=/tmp/kuebiko.rviz)
  camera='pose: {position: {x: -3.6, y: -0.1, z: 5.4}, orientation: {y: 0.5, w: 0.866}}'
  until gz service -s /gui/move_to/pose --reqtype gz.msgs.GUICamera --reptype gz.msgs.Boolean --timeout 2000 \
    --req "$camera" 2>&1 | grep -q true; do sleep 1; done &
fi

exec ros2 launch nav2_bringup tb3_simulation_launch.py "${arguments[@]}" params_file:=/tmp/nav2_params.yaml
