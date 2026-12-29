# "sim" is the simulator image, passed by compose.yaml: the bridge needs the same ROS and Nav2 messages.
FROM sim

RUN apt-get update \
 && apt-get install -y --no-install-recommends python3-pip \
 && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY contract/requirements.txt .
RUN pip install --break-system-packages --no-cache-dir -r requirements.txt

COPY contract/contract.py bridge/bridge.py bridge/logic.py bridge/config.yaml ./
COPY contract/schemas schemas

CMD ["bash", "-c", "source /opt/ros/jazzy/setup.bash && exec python3 bridge.py"]
