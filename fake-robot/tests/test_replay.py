import sys
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

from contract import CHANNELS, Headers, validate
from replay import after, load, prepare

FIXTURES = Path(__file__).parents[2] / "fixtures"
sys.path.append(str(FIXTURES))

from derive import changes, phase  # noqa: E402

START = datetime(2027, 1, 1, tzinfo=timezone.utc)


class PrepareTest(unittest.TestCase):
    def setUp(self):
        self.records = load(FIXTURES / "obstacle.jsonl")
        self.now = datetime(2030, 5, 5, tzinfo=timezone.utc)
        self.result = prepare(self.records, self.now)

    def test_time_moves_to_now_and_keeps_the_spacing(self):
        def times(records):
            return [datetime.fromisoformat(r["message"]["timestamp"]) for r in records]
        before, moved = times(self.records), times(self.result)
        self.assertEqual(self.now, moved[0])
        self.assertEqual([t - before[0] for t in before], [t - moved[0] for t in moved])

    def test_the_last_movement_moves_with_the_rest(self):
        def idle(records):
            return [m["lastMovedAt"] and datetime.fromisoformat(m["timestamp"]) - datetime.fromisoformat(m["lastMovedAt"])
                    for m in (r["message"] for r in records if r["channel"] == "sensors")]
        self.assertTrue(any(idle(self.records)))
        self.assertEqual(idle(self.records), idle(self.result))

    def test_missions_are_new_on_each_replay_and_stay_together(self):
        def missions(records):
            return [r["message"]["orderId"] for r in changes(records)]
        original, renewed = missions(self.records), missions(self.result)
        self.assertEqual(3, len(set(original)))
        self.assertEqual([original.index(m) for m in original], [renewed.index(m) for m in renewed])
        self.assertFalse(set(original) & set(renewed) | set(renewed) & set(missions(prepare(self.records, self.now))))

    def test_the_error_refers_to_the_renewed_mission(self):
        failed = next(r["message"] for r in self.result if r["message"].get("errors"))
        self.assertIn({"referenceKey": "orderId", "referenceValue": failed["orderId"]},
                      failed["errors"][0]["errorReferences"])

    def test_no_mission_stays_no_mission(self):
        self.assertEqual("", next(r["message"]["orderId"] for r in self.result if r["channel"] == "state"))

    def test_result_follows_the_contract(self):
        for record in self.result:
            validate(record["channel"], record["message"])

    def test_the_end_of_the_connection_takes_the_next_number(self):
        online = Headers("tb3-01").message("connection", {"connectionState": "ONLINE"})
        end = after(online, "OFFLINE")
        validate("connection", end)
        self.assertEqual((1, "OFFLINE"), (end["headerId"], end["connectionState"]))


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

    def test_no_number_is_missing(self):
        for name in self.NAMES:
            for channel in CHANNELS:
                with self.subTest(name=name, channel=channel):
                    ids = {r["message"]["headerId"] for r in load(FIXTURES / f"{name}.jsonl") if r["channel"] == channel}
                    self.assertEqual(set(range(min(ids), max(ids) + 1)), ids)

    def test_the_last_movement_is_when_the_odometer_went_up(self):
        for name in ("normal", "battery", "obstacle", "config"):
            with self.subTest(name):
                sensors = [r["message"] for r in load(FIXTURES / f"{name}.jsonl") if r["channel"] == "sensors"]
                for before, now in zip(sensors, sensors[1:]):
                    if now["odometer"] > before["odometer"]:
                        self.assertTrue(before["timestamp"] <= now["lastMovedAt"] <= now["timestamp"], now)
                    else:
                        self.assertEqual(before["lastMovedAt"], now["lastMovedAt"])

    def story(self, name):
        return [phase(r["message"]) for r in changes(load(FIXTURES / f"{name}.jsonl"))]

    def test_each_recording_tells_its_story(self):
        good, failed = ["running", "goal"], ["running", "failed"]
        self.assertEqual(good + good, self.story("normal"))
        for name in ("battery", "obstacle", "config", "config_and_obstacle"):
            self.assertEqual(good + failed + good, self.story(name), name)
        self.assertEqual(good + ["running"], self.story("disconnect"))

    def test_duplicates_repeat_every_message(self):
        records = [(r["channel"], r["message"]["headerId"]) for r in load(FIXTURES / "duplicate_messages.jsonl")]
        self.assertEqual(len(records), 2 * len(set(records)))


if __name__ == "__main__":
    unittest.main()
