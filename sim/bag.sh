#!/usr/bin/env bash
# Record the topics of bag_topics.yaml to /out/bag until SIGINT.
source /opt/ros/jazzy/setup.bash
set -euo pipefail
topics=$(grep -oE '^ +- [^ ]+' /opt/kuebiko/bag_topics.yaml | sed 's/^ *- //')
exec ros2 bag record --storage mcap --storage-preset-profile zstd_small --include-hidden-topics \
  --output /out/bag --topics $topics
