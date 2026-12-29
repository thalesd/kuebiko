#!/usr/bin/env python3
"""Builds the derived recordings from the real ones. Run it with scripts/derive after recording."""
import json
from datetime import datetime, timedelta
from pathlib import Path

from contract import envelope, validate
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


def find(records, message_type, number=1):
    return [r for r in records if r["message"]["type"] == message_type][number - 1]


def build(records, offset, channel, message_type, payload):
    """A message that was not in the recording, stamped with the time of that moment."""
    first = records[0]
    moment = datetime.fromisoformat(first["message"]["timestamp"]) + timedelta(milliseconds=offset - first["offsetMs"])
    message = envelope(first["message"]["robotId"], message_type, payload, moment)
    return {"offsetMs": offset, "channel": channel, "message": message}


def config_and_obstacle():
    """The obstacle recording, with robot_radius also changed during the mission that aborts."""
    records = load("obstacle")
    original = find(records, "config")["message"]["payload"]["values"]
    changed = {key: 1.0 if key.endswith("robot_radius") else value for key, value in original.items()}
    started, aborted = find(records, "mission_started", 2), find(records, "mission_aborted")
    return records + [
        build(records, started["offsetMs"] + 5000, "config", "config", config_payload(changed)),
        build(records, aborted["offsetMs"] + 2000, "config", "config", config_payload(original)),
    ]


def disconnect():
    """The normal recording, cut 5 s into the second mission. The broker then publishes the Last Will."""
    records = load("normal")
    cut = find(records, "mission_started", 2)["offsetMs"] + 5000
    online = find(records, "status")
    will = build(records, cut + 7500, "status", "status", {"status": "offline"})
    will["message"]["timestamp"] = online["message"]["timestamp"]  # Written when the bridge connected.
    return [record for record in records if record["offsetMs"] <= cut] + [will]


def duplicate_messages():
    """The battery recording, with every message delivered again 300 ms later."""
    records = load("battery")
    return records + [{**record, "offsetMs": record["offsetMs"] + 300} for record in records]


if __name__ == "__main__":
    for recording in (config_and_obstacle, disconnect, duplicate_messages):
        save(recording.__name__, recording())
        print(recording.__name__)
