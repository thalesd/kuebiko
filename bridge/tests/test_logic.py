import math
import unittest

from logic import (Battery, InputLost, Inputs, MissionTracker, Odometer, abort_reason, config_payload,
                   near_obstacle_ratio)

ACCEPTED, EXECUTING, CANCELING, SUCCEEDED, CANCELED, ABORTED = 1, 2, 3, 4, 5, 6


class NearObstacleRatioTest(unittest.TestCase):
    def ratio(self, *ranges):
        return near_obstacle_ratio(ranges, range_min=0.1, near=1.0)

    def test_counts_readings_below_the_limit(self):
        self.assertEqual(0.25, self.ratio(0.5, 1.0, 1.5, 3.0))

    def test_infinity_is_a_valid_far_reading(self):
        self.assertEqual(0.5, self.ratio(0.5, math.inf))

    def test_ignores_invalid_readings(self):
        self.assertEqual(1.0, self.ratio(0.5, math.nan, 0.01, -math.inf))

    def test_no_valid_reading(self):
        self.assertEqual(0.0, self.ratio(math.nan))


class InputsTest(unittest.TestCase):
    def setUp(self):
        self.inputs = Inputs(("odom", "scan"), start_timeout=60, timeout=5, now=100)

    def test_waits_for_every_input(self):
        self.inputs.seen("odom", 101)
        self.assertFalse(self.inputs.ready(101))
        self.inputs.seen("scan", 102)
        self.assertTrue(self.inputs.ready(102))

    def test_fails_when_an_input_never_arrives(self):
        self.inputs.seen("odom", 159)
        self.assertFalse(self.inputs.ready(159.9))
        with self.assertRaisesRegex(InputLost, "never received in 60 s: scan$"):
            self.inputs.ready(160)

    def test_fails_when_one_input_stops(self):
        self.inputs.seen("odom", 101)
        self.inputs.seen("scan", 101)
        self.inputs.seen("odom", 106)
        self.assertTrue(self.inputs.ready(105.9))
        with self.assertRaisesRegex(InputLost, "nothing new for 5 s: scan$"):
            self.inputs.ready(106)

    def test_an_input_can_be_needed_only_once(self):
        self.inputs.seen("odom", math.inf)
        self.inputs.seen("scan", 1000)
        self.assertTrue(self.inputs.ready(1000))

    def test_fails_when_the_clock_goes_back(self):
        self.inputs.clock(707.0)
        self.inputs.clock(706.9)  # Out of order, not a restart.
        with self.assertRaisesRegex(InputLost, "went back from 706.9 s to 0.0 s"):
            self.inputs.clock(0.036)


class OdometerTest(unittest.TestCase):
    def test_accumulates_distance_and_not_displacement(self):
        odometer = Odometer(step=0.05)
        for x in (0.0, 1.0, 0.0):
            odometer.update(x, 0.0, recovering=False)
        self.assertAlmostEqual(2.0, odometer.total)

    def test_ignores_jitter(self):
        odometer = Odometer(step=0.05)
        for i in range(1000):
            odometer.update(0.02 * (i % 2), 0.0, recovering=False)
        self.assertEqual(0.0, odometer.total)

    def test_slow_movement_is_not_lost(self):
        odometer = Odometer(step=0.05)
        for i in range(101):
            odometer.update(i * 0.01, 0.0, recovering=False)
        self.assertAlmostEqual(1.0, odometer.total, delta=0.05)

    def test_recovery_does_not_count(self):
        odometer = Odometer(step=0.05)
        odometer.update(0.0, 0.0, recovering=False)
        odometer.update(1.0, 0.0, recovering=False)
        odometer.update(0.7, 0.0, recovering=True)
        odometer.update(0.7, 0.0, recovering=False)
        self.assertAlmostEqual(1.0, odometer.total)
        odometer.update(0.8, 0.0, recovering=False)
        self.assertAlmostEqual(1.1, odometer.total)


class MissionTrackerTest(unittest.TestCase):
    def test_life_of_a_mission(self):
        tracker = MissionTracker()
        self.assertEqual([], tracker.update([("a", ACCEPTED)]))
        self.assertEqual([("a", "started")], tracker.update([("a", EXECUTING)]))
        self.assertEqual("a", tracker.active)
        self.assertEqual([], tracker.update([("a", EXECUTING)]))
        self.assertEqual([("a", "aborted")], tracker.update([("a", ABORTED)]))
        self.assertIsNone(tracker.active)

    def test_missions_finished_before_the_bridge_started_are_ignored(self):
        tracker = MissionTracker()
        self.assertEqual([], tracker.update([("old", ABORTED)]))
        self.assertEqual([("new", "started")], tracker.update([("old", ABORTED), ("new", EXECUTING)]))

    def test_canceling_mission_is_still_active(self):
        tracker = MissionTracker()
        tracker.update([("a", EXECUTING)])
        self.assertEqual([], tracker.update([("a", CANCELING)]))
        self.assertEqual("a", tracker.active)
        self.assertEqual([("a", "canceled")], tracker.update([("a", CANCELED)]))

    def test_replaced_mission_does_not_clear_the_new_one(self):
        tracker = MissionTracker()
        tracker.update([("a", EXECUTING)])
        tracker.update([("a", EXECUTING), ("b", EXECUTING)])
        self.assertEqual([("a", "aborted")], tracker.update([("a", ABORTED), ("b", EXECUTING)]))
        self.assertEqual("b", tracker.active)


class BatteryTest(unittest.TestCase):
    def test_drains_and_stops_at_zero(self):
        battery = Battery(level=1.0, idle_drain=0.1, moving_drain=0.5, depleted_at=5.0)
        battery.tick(1, moving=False)
        self.assertAlmostEqual(0.9, battery.level)
        battery.tick(1, moving=True)
        self.assertAlmostEqual(0.4, battery.level)
        battery.tick(10, moving=True)
        self.assertEqual(0.0, battery.level)

    def test_depleted_at_the_exact_limit(self):
        battery = Battery(level=5.01, idle_drain=0.01, moving_drain=0.01, depleted_at=5.0)
        self.assertFalse(battery.depleted)
        battery.level = 5.0
        self.assertTrue(battery.depleted)


class AbortReasonTest(unittest.TestCase):
    def test_uses_the_nav2_text_when_there_is_one(self):
        self.assertEqual("NO_VALID_PATH (208): no way", abort_reason(208, "no way", {208: "NO_VALID_PATH"}))

    def test_falls_back_to_the_code(self):
        self.assertEqual("NO_VALID_PATH (208)", abort_reason(208, "", {208: "NO_VALID_PATH"}))
        self.assertEqual("UNKNOWN (999)", abort_reason(999, "", {}))

    def test_nav2_can_abort_without_a_code(self):
        self.assertEqual("no reason given by Nav2", abort_reason(0, "", {}))
        self.assertEqual("some text", abort_reason(0, "some text", {}))


class ConfigPayloadTest(unittest.TestCase):
    def test_hash_does_not_depend_on_order(self):
        self.assertEqual(config_payload({"a": 1.0, "b": 2.0}), config_payload({"b": 2.0, "a": 1.0}))

    def test_hash_changes_with_a_value(self):
        self.assertNotEqual(config_payload({"a": 0.22})["hash"], config_payload({"a": 1.0})["hash"])


if __name__ == "__main__":
    unittest.main()
