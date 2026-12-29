"""The MQTT contract, shared by the bridge and the fake robot. The API has its own implementation."""
import json
import uuid
from datetime import datetime, timezone
from pathlib import Path

from jsonschema import Draft202012Validator

# channel: (QoS, retained)
CHANNELS = {"telemetry": (0, False), "events": (1, False), "config": (1, True), "status": (1, True)}

_VALIDATORS = {
    channel: Draft202012Validator(json.loads(
        (Path(__file__).parent / "schemas" / f"{channel}.schema.json").read_text("utf-8")))
    for channel in CHANNELS
}


def topic(robot_id, channel):
    return f"robots/{robot_id}/{channel}"


def format_time(moment):
    return moment.astimezone(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def envelope(robot_id, message_type, payload, moment=None):
    return {
        "schemaVersion": 1,
        "messageId": str(uuid.uuid4()),
        "robotId": robot_id,
        "timestamp": format_time(moment or datetime.now(timezone.utc)),
        "type": message_type,
        "payload": payload,
    }


def validate(channel, message):
    """Raise jsonschema.ValidationError if the message breaks the contract."""
    _VALIDATORS[channel].validate(message)


def encode(channel, message):
    validate(channel, message)
    return json.dumps(message, separators=(",", ":"), allow_nan=False)
