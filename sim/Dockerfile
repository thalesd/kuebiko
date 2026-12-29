# Every ROS package comes from a dated snapshot: the live ROS apt repository
# deletes old versions, so pinning package versions there would break on its next sync.
FROM ubuntu:24.04@sha256:541f4bc68ba6724c7bbf055e3f8e9fd1be134f690a5521a22e7904249ed82f09 AS sim

ARG ROS_SNAPSHOT=2026-11-16
ARG ROS_SNAPSHOT_KEY=4B63CF8FDE49746E98FA01DDAD19BAB3CBF125EA

ENV DEBIAN_FRONTEND=noninteractive LANG=C.UTF-8

RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl gnupg \
 && curl -fsSL "https://keyserver.ubuntu.com/pks/lookup?op=get&search=0x${ROS_SNAPSHOT_KEY}" -o /tmp/ros.asc \
 && gpg --show-keys --with-colons /tmp/ros.asc | grep -q "^fpr:*${ROS_SNAPSHOT_KEY}:" \
 && gpg --dearmor -o /usr/share/keyrings/ros-snapshot.gpg /tmp/ros.asc \
 && echo "deb [signed-by=/usr/share/keyrings/ros-snapshot.gpg] http://snapshots.ros.org/jazzy/${ROS_SNAPSHOT}/ubuntu noble main" \
      > /etc/apt/sources.list.d/ros.list \
 && rm -rf /tmp/ros.asc /var/lib/apt/lists/*

# Mesa provides the software rendering that the simulated laser needs without a GPU.
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      ros-jazzy-ros-base \
      ros-jazzy-nav2-bringup \
      ros-jazzy-rmw-cyclonedds-cpp \
      libegl-mesa0 libgl1-mesa-dri libglx-mesa0 \
 && rm -rf /var/lib/apt/lists/*

# The simulator with its windows: see compose.gui.yaml.
FROM sim AS gui
RUN apt-get update \
 && apt-get install -y --no-install-recommends ros-jazzy-rviz2 libgl1 libxcb-cursor0 \
 && rm -rf /var/lib/apt/lists/*
