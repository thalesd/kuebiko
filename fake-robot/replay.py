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

from contract import delivery, encode, format_time, topic


def load(path):
    return [json.loads(line) for line in Path(path).read_text("utf-8").splitlines()]


def prepare(records, start):
    """Move a recording to `start`, with new missions.

    headerId stays: with a newer timestamp, a number that goes back means that the robot restarted.
    """
    first = datetime.fromisoformat(records[0]["message"]["timestamp"])

    def move(time):
        return format_time(start + (datetime.fromisoformat(time) - first))
    ids = defaultdict(lambda: str(uuid.uuid4()), {"": ""})
    result = []
    for record in records:
        message = json.loads(json.dumps(record["message"]))
        message["timestamp"] = move(message["timestamp"])
        if message.get("lastMovedAt"):
            message["lastMovedAt"] = move(message["lastMovedAt"])
        if "orderId" in message:
            message["orderId"] = ids[message["orderId"]]
        for error in message.get("errors", ()):
            for reference in error["errorReferences"]:
                if reference["referenceKey"] == "orderId":
                    reference["referenceValue"] = ids[reference["referenceValue"]]
        result.append({**record, "message": message})
    return result


def after(connection, state):
    """The next message of the connection topic."""
    return {**connection, "headerId": connection["headerId"] + 1, "timestamp": format_time(datetime.now(timezone.utc)),
            "connectionState": state}


def describe(message):
    if "connectionState" in message:
        return message["connectionState"]
    if "values" in message:
        return json.dumps(message["values"])
    errors = ",".join(error["errorType"] for error in message["errors"])
    return f"order {message['orderId'] or 'none'} at {message['lastNodeId'] or 'none'} {errors}"


def main():
    records = load(Path(os.environ.get("FIXTURES", "/fixtures")) / f"{sys.argv[1]}.jsonl")
    robot_id = records[0]["message"]["serialNumber"]
    last = [record["message"] for record in records if record["channel"] == "connection"][-1]

    def publish(channel, message):
        return client.publish(topic(robot_id, channel), encode(channel, message), *delivery(channel))

    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"fake-{robot_id}")
    client.will_set(topic(robot_id, "connection"), encode("connection", after(last, "CONNECTION_BROKEN")),
                    *delivery("connection"))
    client.connect(os.environ["MQTT_HOST"], int(os.environ.get("MQTT_PORT", 1883)))
    client.loop_start()

    begin, told = time.monotonic(), None
    offset = timedelta(milliseconds=records[0]["offsetMs"])
    for record in prepare(records, datetime.now(timezone.utc) + offset):
        time.sleep(max(0.0, begin + record["offsetMs"] / 1000 - time.monotonic()))
        channel, message = record["channel"], record["message"]
        publish(channel, message)
        if channel in ("connection", "config", "state") and describe(message) != told:
            told = describe(message)
            print(message["timestamp"], channel, told, flush=True)
    if last["connectionState"] == "ONLINE":
        publish("connection", after(last, "OFFLINE")).wait_for_publish(5)
    client.disconnect()
    client.loop_stop()


if __name__ == "__main__":
    main()
