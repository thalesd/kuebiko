#!/usr/bin/env python3
"""Records every message of one robot to stdout, one JSON per line, until SIGTERM."""
import json
import os
import signal
import sys
import threading
import time

import paho.mqtt.client as mqtt

from contract import CHANNELS, topic, validate


def main():
    robot_id, start, stop = os.environ["ROBOT_ID"], time.monotonic(), threading.Event()
    failures = []

    def on_message(_client, _data, received):
        channel, message = received.topic.rsplit("/", 1)[1], json.loads(received.payload)
        try:
            validate(channel, message)
        except Exception as error:
            failures.append(error)
            stop.set()
            return
        offset = round((time.monotonic() - start) * 1000)
        print(json.dumps({"offsetMs": offset, "channel": channel, "message": message}, separators=(",", ":")),
              flush=True)

    signal.signal(signal.SIGTERM, lambda *_: stop.set())
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2)
    client.on_message = on_message
    client.on_connect = lambda c, *_: c.subscribe([(topic(robot_id, channel), 1) for channel in CHANNELS])
    client.connect(os.environ["MQTT_HOST"], int(os.environ.get("MQTT_PORT", 1883)))
    client.loop_start()
    stop.wait()
    client.loop_stop()
    if failures:
        sys.exit(f"message breaks the contract: {failures[0]}")


if __name__ == "__main__":
    main()
