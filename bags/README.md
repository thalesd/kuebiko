# Rosbags

What the robot itself went through, recorded by `scripts/record` in the same run as `fixtures/<name>.jsonl`.
The product never reads these files: they are for investigating a fault and for checking a diagnosis.

- `<name>/bag/`: rosbag2 in MCAP format, with the topics listed in `sim/bag_topics.yaml`: laser, odometry, TF,
  costmaps, plan, velocity commands, action status, logs and parameter changes.
- `<name>/manifest.json`:
  - `fault`: true cause, named as in the diagnosis (`null` in `normal`); `causedAt`, just before the first change;
    `confirmedAt`, when it was in effect; `undoneAt`; and its parameters.
  - `missions`: how each one ended.
  - `versions`: git commit, simulator image and ROS packages.
  - `configuration`: every parameter of the Nav2 nodes and of the bridge, read before the first mission.

Bag timestamps and the manifest use real time in UTC. Message headers use simulator time; `/clock` links the two.

```bash
docker run --rm -v "$PWD/bags:/bags:ro" kuebiko-sim:m0 \
  bash -c 'source /opt/ros/jazzy/setup.bash && ros2 bag info /bags/obstacle/bag'
```
