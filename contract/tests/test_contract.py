import json
import unittest
import uuid
from datetime import datetime, timedelta, timezone

from contract import CHANNELS, Headers, encode, format_time, topic, validate
from jsonschema import ValidationError

from logic import Order

POSITION = {"x": 1.2, "y": -0.45, "theta": 0.31, "mapId": "tb3_sandbox", "localized": True}
VELOCITY = {"vx": 0.18, "vy": 0.0, "omega": 0.05}
LASER = {"totalBeams": 360, "validBeams": 342, "tooCloseBeams": 0, "nearObstacleRatio": 0.12}
BODIES = {
    "connection": {"connectionState": "ONLINE"},
    "state": {**Order().body(), "mobileRobotPosition": POSITION, "velocity": VELOCITY, "driving": True,
              "actionStates": [], "instantActionStates": [], "powerSupply": {"stateOfCharge": 76.5, "charging": False},
              "operatingMode": "AUTOMATIC", "safetyState": {"activeEmergencyStop": "NONE", "fieldViolation": False}},
    "visualization": {"referenceStateHeaderId": 120, "mobileRobotPosition": POSITION, "velocity": VELOCITY},
    "config": {"hash": "a" * 64, "values": {"local_costmap.robot_radius": 0.22}},
    "sensors": {"odometer": 14.35, "lastMovedAt": "2027-01-10T14:03:22.120Z", "laser": LASER},
}


class ContractTest(unittest.TestCase):
    def accepts(self, channel, body):
        validate(channel, Headers("tb3-01").message(channel, body))

    def rejects(self, channel, body):
        with self.assertRaises(ValidationError):
            self.accepts(channel, body)

    def test_every_message_is_accepted_and_needs_every_field(self):
        self.assertEqual(set(CHANNELS), set(BODIES))
        for channel, body in BODIES.items():
            good = Headers("tb3-01").message(channel, body)
            validate(channel, good)
            for field in good:
                if channel in ("state", "visualization") and field in ("mobileRobotPosition", "velocity"):
                    continue  # Optional in the standard.
                with self.subTest(channel=channel, field=field), self.assertRaises(ValidationError):
                    validate(channel, {key: value for key, value in good.items() if key != field})

    def test_every_state_of_an_order_is_accepted(self):
        mission = str(uuid.uuid4())
        for change in ("started", "succeeded", "canceled", "aborted", "depleted"):
            order = Order()
            order.apply(mission, "started")
            order.apply(mission, change, "NO_VALID_PATH (208)")
            with self.subTest(change):
                self.accepts("state", {**BODIES["state"], **order.body()})

    def test_limits(self):
        for field, value in (("nearObstacleRatio", 1.01), ("validBeams", -1), ("extra", 1)):
            with self.subTest(field):
                self.rejects("sensors", {**BODIES["sensors"], "laser": {**LASER, field: value}})
        self.accepts("sensors", {**BODIES["sensors"], "laser": {**LASER, "nearObstacleRatio": None}})
        self.rejects("sensors", {**BODIES["sensors"], "odometer": -1})
        self.accepts("sensors", {**BODIES["sensors"], "lastMovedAt": None})
        self.rejects("sensors", {**BODIES["sensors"], "lastMovedAt": "2027-01-10T14:03:22.120"})
        self.rejects("config", {"hash": "abc", "values": {"a": 1}})
        self.rejects("config", {"hash": "a" * 64, "values": {}})
        self.rejects("connection", {"connectionState": "ASLEEP"})
        self.rejects("state", {**BODIES["state"], "powerSupply": {"stateOfCharge": 100.1, "charging": False}})
        self.rejects("visualization", {**BODIES["visualization"], "mobileRobotPosition": {**POSITION, "theta": 3.2}})

    def test_topics(self):
        self.assertEqual("vda5050/v3/ROBOTIS/tb3-01/state", topic("tb3-01", "state"))
        self.assertEqual("kuebiko/v1/ROBOTIS/tb3-01/sensors", topic("tb3-01", "sensors"))

    def test_header_ids_go_up_by_topic(self):
        headers = Headers("tb3-01")
        ids = [headers.message(channel, {})["headerId"] for channel in ("state", "state", "sensors", "state")]
        self.assertEqual([0, 1, 0, 2], ids)
        self.assertEqual(4, headers.preview("state", {}, ahead=1)["headerId"])
        self.assertEqual(3, headers.message("state", {})["headerId"])

    def test_timestamp_is_utc_with_milliseconds(self):
        local = datetime(2027, 1, 10, 11, 3, 22, 120999, timezone(timedelta(hours=-3)))
        self.assertEqual("2027-01-10T14:03:22.120Z", format_time(local))
        self.assertEqual("2027-01-10T14:03:22.000Z", format_time(datetime(2027, 1, 10, 14, 3, 22, 0, timezone.utc)))

    def test_encode_refuses_an_invalid_message(self):
        good = Headers("tb3-01").message("connection", BODIES["connection"])
        self.assertEqual(good, json.loads(encode("connection", good)))
        with self.assertRaises(ValidationError):
            encode("sensors", good)


if __name__ == "__main__":
    unittest.main()
