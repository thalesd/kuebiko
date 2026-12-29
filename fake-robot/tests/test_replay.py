import json
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

from contract import CHANNELS, envelope, validate
from replay import load, prepare

START = datetime(2027, 1, 1, tzinfo=timezone.utc)
FIXTURES = Path(__file__).parents[2] / "fixtures"


def line(offset, channel, message_type, payload):
    message = envelope("tb3-01", message_type, payload, START + timedelta(seconds=offset))
    return {"offsetMs": offset * 1000, "channel": channel, "message": message}


class PrepareTest(unittest.TestCase):
    def setUp(self):
        mission = "11111111-1111-4111-8111-111111111111"
        started = line(1, "events", "mission_started", {"missionId": mission})
        self.recording = [line(0, "status", "status", {"status": "online"}), started, {**started, "offsetMs": 1500},
                          line(2, "events", "mission_succeeded", {"missionId": mission})]
        self.now = datetime(2030, 5, 5, tzinfo=timezone.utc)
        self.result = prepare(self.recording, self.now)

    def test_time_moves_to_now_and_keeps_the_spacing(self):
        self.assertEqual(["2030-05-05T00:00:00.000Z", "2030-05-05T00:00:01.000Z", "2030-05-05T00:00:01.000Z",
                          "2030-05-05T00:00:02.000Z"], [r["message"]["timestamp"] for r in self.result])

    def test_ids_are_new_on_each_replay(self):
        again = prepare(self.recording, self.now)
        self.assertNotEqual(self.result[0]["message"]["messageId"], again[0]["message"]["messageId"])
        self.assertNotEqual(self.recording[0]["message"]["messageId"], self.result[0]["message"]["messageId"])

    def test_repeated_messages_stay_repeated(self):
        ids = [r["message"]["messageId"] for r in self.result]
        self.assertEqual(ids[1], ids[2])
        self.assertEqual(3, len(set(ids)))

    def test_events_of_one_mission_stay_together(self):
        missions = {r["message"]["payload"].get("missionId") for r in self.result[1:]}
        self.assertEqual(1, len(missions))
        self.assertNotIn(self.recording[1]["message"]["payload"]["missionId"], missions)

    def test_result_follows_the_contract(self):
        for record in self.result:
            validate(record["channel"], record["message"])


class FixturesTest(unittest.TestCase):
    NAMES = ("normal", "battery", "obstacle", "config", "config_and_obstacle", "disconnect", "duplicate_messages")

    def test_every_recording_follows_the_contract(self):
        for name in self.NAMES:
            with self.subTest(name):
                records = load(FIXTURES / f"{name}.jsonl")
                offsets = [r["offsetMs"] for r in records]
                self.assertEqual(sorted(offsets), offsets)
                self.assertEqual(set(CHANNELS), {r["channel"] for r in records})
                for record in records:
                    validate(record["channel"], record["message"])


    def story(self, name):
        return [r["message"]["type"] for r in load(FIXTURES / f"{name}.jsonl") if r["channel"] == "events"]

    def test_each_recording_tells_its_story(self):
        good = ["mission_started", "mission_succeeded"]
        aborted = good + ["mission_started", "mission_aborted"] + good
        self.assertEqual(good + good, self.story("normal"))
        self.assertEqual(good + ["mission_started", "battery_depleted"] + good, self.story("battery"))
        for name in ("obstacle", "config", "config_and_obstacle"):
            self.assertEqual(aborted, self.story(name), name)
        self.assertEqual(good + ["mission_started"], self.story("disconnect"))

    def test_duplicates_repeat_every_message_id(self):
        ids = [r["message"]["messageId"] for r in load(FIXTURES / "duplicate_messages.jsonl")]
        self.assertEqual(len(ids), 2 * len(set(ids)))


if __name__ == "__main__":
    unittest.main()
