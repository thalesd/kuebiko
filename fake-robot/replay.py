#!/usr/bin/env python3
"""Plays a recording as if the robot were running now. Usage: replay.py <fixture name>"""
import json
import os
import sys
import time
import uuid
from collections import defaultdict
from datetime import datetime, timedelta, timezone
from pathlib import Path

import paho.mqtt.client as mqtt

from contract import CHANNELS, encode, envelope, format_time, topic


def load(path):
    return [json.loads(line) for line in Path(path).read_text("utf-8").splitlines()]


def prepare(records, start):
    """Move a recording to `start`, with new ids.

    With the original ids a second replay would be ignored as already seen. Ids are replaced
    consistently, so a message repeated in the recording is still repeated.
    """
    first = datetime.fromisoformat(records[0]["message"]["timestamp"])
    ids = defaultdict(lambda: str(uuid.uuid4()))
    result = []
    for record in records:
        message = record["message"]
        payload = dict(message["payload"])
        if payload.get("missionId"):
            payload["missionId"] = ids[payload["missionId"]]
        moment = start + (datetime.fromisoformat(message["timestamp"]) - first)
        result.append({**record, "message": {**message, "messageId": ids[message["messageId"]],
                                             "timestamp": format_time(moment), "payload": payload}})
    return result


def main():
    records = load(Path(os.environ.get("FIXTURES", "/fixtures")) / f"{sys.argv[1]}.jsonl")
    robot_id = records[0]["message"]["robotId"]
    offline = encode("status", envelope(robot_id, "status", {"status": "offline"}))
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"fake-{robot_id}")
    client.will_set(topic(robot_id, "status"), offline, *CHANNELS["status"])
    client.connect(os.environ["MQTT_HOST"], int(os.environ.get("MQTT_PORT", 1883)))
    client.loop_start()

    begin = time.monotonic()
    offset = timedelta(milliseconds=records[0]["offsetMs"])
    for record in prepare(records, datetime.now(timezone.utc) + offset):
        time.sleep(max(0.0, begin + record["offsetMs"] / 1000 - time.monotonic()))
        channel, message = record["channel"], record["message"]
        client.publish(topic(robot_id, channel), encode(channel, message), *CHANNELS[channel])
        if channel != "telemetry":
            print(message["timestamp"], message["type"], json.dumps(message["payload"]), flush=True)
    offline = encode("status", envelope(robot_id, "status", {"status": "offline"}))
    client.publish(topic(robot_id, "status"), offline, *CHANNELS["status"]).wait_for_publish(5)
    client.disconnect()
    client.loop_stop()


if __name__ == "__main__":
    main()
