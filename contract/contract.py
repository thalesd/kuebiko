"""The MQTT contract, shared by the bridge and the fake robot. The API has its own implementation."""
import json
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import NamedTuple

from jsonschema import Draft202012Validator

VDA_VERSION, CONFIG_VERSION, SENSORS_VERSION = "3.0.1", "1.0.0", "1.1.0"
MANUFACTURER = "ROBOTIS"


class Channel(NamedTuple):
    prefix: str
    version: str
    qos: int
    retained: bool


# The key is the last part of the topic.
CHANNELS = {
    "connection": Channel("vda5050/v3", VDA_VERSION, 1, True),
    "state": Channel("vda5050/v3", VDA_VERSION, 0, False),
    "visualization": Channel("vda5050/v3", VDA_VERSION, 0, False),
    "config": Channel("kuebiko/v1", CONFIG_VERSION, 1, True),
    "sensors": Channel("kuebiko/v1", SENSORS_VERSION, 0, False),
}

_VALIDATORS = {
    channel: Draft202012Validator(json.loads(
        (Path(__file__).parent / "schemas" / f"{channel}.schema.json").read_text("utf-8")))
    for channel in CHANNELS
}


def topic(serial_number, channel):
    return f"{CHANNELS[channel].prefix}/{MANUFACTURER}/{serial_number}/{channel}"


def delivery(channel):
    """QoS and retained, in the order that paho takes them."""
    return CHANNELS[channel].qos, CHANNELS[channel].retained


def format_time(moment):
    return moment.astimezone(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


class Headers:
    """Numbers the messages of one robot: headerId goes up by one per topic."""

    def __init__(self, serial_number):
        self._serial_number, self._next = serial_number, defaultdict(int)

    def skip(self, channel):
        self._next[channel] += 1

    def preview(self, channel, body, moment=None, ahead=0):
        """A message that does not use up its number."""
        return {
            "headerId": self._next[channel] + ahead,
            "timestamp": format_time(moment or datetime.now(timezone.utc)),
            "version": CHANNELS[channel].version,
            "manufacturer": MANUFACTURER,
            "serialNumber": self._serial_number,
            **body,
        }

    def message(self, channel, body, moment=None):
        message = self.preview(channel, body, moment)
        self.skip(channel)
        return message


def validate(channel, message):
    """Raise jsonschema.ValidationError if the message breaks the contract."""
    _VALIDATORS[channel].validate(message)


def encode(channel, message):
    validate(channel, message)
    return json.dumps(message, separators=(",", ":"), allow_nan=False)
