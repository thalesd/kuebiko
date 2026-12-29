#!/usr/bin/env python3
"""Builds the derived recordings from the real ones. Run it with scripts/derive after recording."""
import json
from datetime import datetime, timedelta
from pathlib import Path

from contract import format_time, validate
from logic import config_payload

HERE = Path(__file__).parent


def load(name):
    return [json.loads(line) for line in (HERE / f"{name}.jsonl").read_text("utf-8").splitlines()]


def save(name, records):
    records.sort(key=lambda record: record["offsetMs"])  # Stable: simultaneous messages keep their order.
    for record in records:
        validate(record["channel"], record["message"])
    text = "".join(json.dumps(record, separators=(",", ":")) + "\n" for record in records)
    (HERE / f"{name}.jsonl").write_text(text, "utf-8", newline="\n")


def phase(message):
    """What a state says about its order."""
    if message["errors"]:
        return "failed"
    return "running" if message["nodeStates"] else message["lastNodeId"]


def changes(records):
    """The state messages that begin or end a mission."""
    result, last = [], None
    for record in records:
        if record["channel"] == "state":
            now = (record["message"]["orderId"], phase(record["message"]))
            if now[0] and now != last:
                result.append(record)
            last = now
    return result


def first(records, channel):
    return next(record for record in records if record["channel"] == channel)


def build(records, offset, original, **changed):
    """A message that was not in the recording, stamped with the time of that moment."""
    start = records[0]
    moment = datetime.fromisoformat(start["message"]["timestamp"]) + timedelta(milliseconds=offset - start["offsetMs"])
    message = {**original["message"], "timestamp": format_time(moment), **changed}
    return {**original, "offsetMs": offset, "message": message}


def config_and_obstacle():
    """The obstacle recording, with robot_radius also changed during the mission that aborts."""
    records = load("obstacle")
    config = first(records, "config")
    number, original = config["message"]["headerId"], config["message"]["values"]
    changed = {key: 1.0 if key.endswith("robot_radius") else value for key, value in original.items()}
    started, aborted = changes(records)[2:4]
    return records + [
        build(records, started["offsetMs"] + 5000, config, headerId=number + 1, **config_payload(changed)),
        build(records, aborted["offsetMs"] + 2000, config, headerId=number + 2, **config_payload(original)),
    ]


def disconnect():
    """The normal recording, cut 5 s into the second mission. The broker then publishes the Last Will."""
    records = load("normal")
    cut = changes(records)[2]["offsetMs"] + 5000
    online = first(records, "connection")
    will = build(records, cut + 7500, online, headerId=online["message"]["headerId"] + 1,
                 timestamp=online["message"]["timestamp"],  # Written when the bridge connected.
                 connectionState="CONNECTION_BROKEN")
    return [record for record in records if record["offsetMs"] <= cut] + [will]


def duplicate_messages():
    """The battery recording, with every message delivered again 300 ms later."""
    records = load("battery")
    return records + [{**record, "offsetMs": record["offsetMs"] + 300} for record in records]


if __name__ == "__main__":
    for recording in (config_and_obstacle, disconnect, duplicate_messages):
        save(recording.__name__, recording())
        print(recording.__name__)
