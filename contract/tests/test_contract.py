import copy
import json
import unittest
import uuid
from datetime import datetime, timedelta, timezone

from contract import encode, envelope, format_time, validate
from jsonschema import ValidationError

MISSION = str(uuid.uuid4())
TELEMETRY = {"pose": {"x": 1.2, "y": -0.45, "yaw": 0.31}, "odometer": 14.35, "linearSpeed": 0.18,
             "batteryPercent": 76.5, "nearObstacleRatio": 0.12, "missionId": MISSION}


class ContractTest(unittest.TestCase):
    def accepts(self, channel, message_type, payload):
        validate(channel, envelope("tb3-01", message_type, payload))

    def rejects(self, channel, message_type, payload):
        with self.assertRaises(ValidationError):
            self.accepts(channel, message_type, payload)

    def test_telemetry(self):
        self.accepts("telemetry", "telemetry", TELEMETRY)
        self.accepts("telemetry", "telemetry", {**TELEMETRY, "missionId": None})

    def test_telemetry_requires_every_field(self):
        for field in TELEMETRY:
            with self.subTest(field):
                self.rejects("telemetry", "telemetry", {k: v for k, v in TELEMETRY.items() if k != field})

    def test_telemetry_limits(self):
        for field, value in (("batteryPercent", 100.1), ("batteryPercent", -0.1), ("nearObstacleRatio", 1.01),
                             ("odometer", -1), ("missionId", "not-a-uuid"), ("extra", 1)):
            with self.subTest(field=field, value=value):
                self.rejects("telemetry", "telemetry", {**TELEMETRY, field: value})

    def test_events(self):
        for name in ("mission_started", "mission_succeeded", "battery_depleted"):
            with self.subTest(name):
                self.accepts("events", name, {"missionId": MISSION})
                self.rejects("events", name, {"missionId": MISSION, "reason": "only aborted has one"})
                self.rejects("events", name, {})
        self.accepts("events", "mission_aborted", {"missionId": MISSION, "reason": "NO_VALID_PATH"})
        self.rejects("events", "mission_aborted", {"missionId": MISSION})
        self.rejects("events", "mission_paused", {"missionId": MISSION})

    def test_config(self):
        self.accepts("config", "config", {"hash": "a" * 64, "values": {"local_costmap.robot_radius": 0.22}})
        self.rejects("config", "config", {"hash": "abc", "values": {"a": 1}})
        self.rejects("config", "config", {"hash": "a" * 64, "values": {}})

    def test_status(self):
        self.accepts("status", "status", {"status": "offline"})
        self.rejects("status", "status", {"status": "sleeping"})

    def test_envelope_requires_every_field(self):
        good = envelope("tb3-01", "status", {"status": "online"})
        for field in good:
            with self.subTest(field):
                bad = copy.deepcopy(good)
                del bad[field]
                with self.assertRaises(ValidationError):
                    validate("status", bad)
        with self.assertRaises(ValidationError):
            validate("status", {**good, "schemaVersion": 2})

    def test_timestamp_is_utc_with_milliseconds(self):
        local = datetime(2027, 1, 10, 11, 3, 22, 120999, timezone(timedelta(hours=-3)))
        self.assertEqual("2027-01-10T14:03:22.120Z", format_time(local))
        whole_second = datetime(2027, 1, 10, 14, 3, 22, 0, timezone.utc)
        self.assertEqual("2027-01-10T14:03:22.000Z", format_time(whole_second))

    def test_encode_refuses_an_invalid_message(self):
        good = envelope("tb3-01", "status", {"status": "online"})
        self.assertEqual(good, json.loads(encode("status", good)))
        with self.assertRaises(ValidationError):
            encode("telemetry", good)


if __name__ == "__main__":
    unittest.main()
