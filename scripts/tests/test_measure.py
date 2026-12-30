import sys
import unittest
import unittest.mock
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parents[1]))
import measure

FAULT_AT, ENDED_AT, RECOVERY_AT = "10:00:10", "10:00:30", "10:01:00"


def at(clock):
    return f"2027-01-10T{clock}.1234567+00:00"  # .NET writes seven digits.


def mission(phase, outcome, start, fault=None, meters=3.2):
    return {"phase": phase, "outcome": outcome, "startedAt": at(start), "endedAt": at(ENDED_AT), "metersDriven": meters, "error": None,
            "fault": fault and {"at": at(fault)}}


def incident(cause="obstacle", opened=ENDED_AT, stopped="10:00:12", ended=ENDED_AT, resolved="10:01:10", name="a"):
    return {"id": name, "cause": cause, "candidates": [] if cause == "unknown" else [cause], "causeAtOpening": None,
            "stoppedAt": at(stopped), "openedAt": at(opened), "missionEndedAt": ended and at(ended),
            "resolvedAt": resolved and at(resolved), "downtimeSeconds": 58.0 if resolved else None,
            "stoppedEarlier": False}


def fault_run(*incidents, scenario="obstacle", outcome="aborted", fault=FAULT_AT, errors=(), number=1):
    return measure.judge(scenario, {"number": number, "errors": list(errors), "incidents": list(incidents), "missions": [
        mission("reference", "succeeded", "09:59:00"), mission("fault", outcome, "10:00:00", fault),
        mission("recovery", "succeeded", RECOVERY_AT)]})


def api_off_run(*incidents, earlier=False, diagnosed=8.5):
    return measure.judge("obstacle", {**fault_run(), "errors": [], "apiOffSeconds": 70.0, "diagnosedAfterStart": diagnosed,
                                      "incidents": [{**incident, "stoppedEarlier": earlier} for incident in incidents]})


def normal_run(*incidents, outcome="succeeded", meters=3.2):
    return measure.judge("normal", {"number": 1, "errors": [], "incidents": list(incidents),
                                    "missions": [mission("normal", outcome, "10:00:00", meters=meters)]})


def result(runs):
    return {"runs": runs, "interrupted": False, "date": at("09:00:00"), "gitCommit": "0" * 40, "gitDirty": True,
            "cpuCount": 12, "simulatorRestarts": 1, "imagesBuilt": True, "images": {"api": "sha256:" + "a" * 64}}


def statuses(scenario, runs, needed=10):
    return [status for _, status, _ in measure.criteria(scenario, result(runs), needed)]


class DetectionTests(unittest.TestCase):
    def test_after_the_event_the_limit_is_5_s(self):
        self.assertEqual({"by": "event", "seconds": 5.0, "limitSeconds": 5.0, "withinLimit": True},
                         measure.detection(incident(opened="10:00:35")))
        self.assertFalse(measure.detection(incident(opened="10:00:36"))["withinLimit"])

    def test_before_the_event_it_counts_from_the_last_movement(self):
        self.assertEqual({"by": "no movement", "seconds": 16.0, "limitSeconds": 20.0, "withinLimit": True},
                         measure.detection(incident(opened="10:00:28")))
        self.assertFalse(measure.detection(incident(opened="10:00:33", ended=None))["withinLimit"])


class JudgeTests(unittest.TestCase):
    def test_right(self):
        run = fault_run(incident())
        self.assertEqual(("right", True, []), (run["verdict"], run["passed"], run["problems"]))

    def test_unknown_is_not_wrong_but_does_not_pass(self):
        run = fault_run(incident("unknown"))
        self.assertEqual(("unknown", False), (run["verdict"], run["passed"]))

    def test_wrong(self):
        run = fault_run(incident("configuration"))
        self.assertEqual(("wrong", False), (run["verdict"], run["passed"]))

    def test_missing_incident(self):
        run = fault_run()
        self.assertEqual(("none", False), (run["verdict"], run["passed"]))
        self.assertIn("0 incidents instead of 1", run["problems"])

    def test_extra_incident_fails_a_run_with_the_right_cause(self):
        run = fault_run(incident(), incident("unknown", opened="10:01:20", ended="10:01:20", name="b"))
        self.assertEqual(("right", False), (run["verdict"], run["passed"]))

    def test_a_cause_without_a_fault_is_wrong_even_if_it_is_the_expected_one(self):
        self.assertEqual("wrong", fault_run(incident(opened="10:00:05", ended="10:00:05"))["verdict"])
        self.assertEqual("wrong", fault_run(incident(), incident(opened="10:01:20", name="b"))["verdict"])
        self.assertEqual("wrong", fault_run(incident(), fault=None)["verdict"])

    def test_a_canceled_mission_confirms_the_battery_fault_only(self):
        self.assertTrue(fault_run(incident("battery_depleted"), scenario="battery", outcome="canceled", fault=None)["passed"])
        self.assertIn("the fault was not caused",
                      fault_run(incident(), outcome="canceled", fault=None)["problems"])

    def test_unexpected_outcome_unresolved_incident_and_errors_fail(self):
        self.assertFalse(fault_run(incident(), outcome="timeout")["passed"])
        self.assertFalse(fault_run(incident(resolved=None))["passed"])
        self.assertFalse(fault_run(incident(), errors=["the API did not answer"])["passed"])

    def test_run_not_performed(self):
        run = measure.judge("config", {"number": 1, "errors": ["not performed"], "incidents": [], "missions": []})
        self.assertEqual(("none", False), (run["verdict"], run["passed"]))

    def test_normal(self):
        self.assertTrue(normal_run()["passed"])
        self.assertFalse(normal_run(incident("unknown"))["passed"])
        self.assertFalse(normal_run(outcome="aborted")["passed"])
        self.assertFalse(normal_run(meters=0.0)["passed"], "a robot already at its goal proves nothing")


class ApiOffTests(unittest.TestCase):
    late = incident(opened="10:00:50", stopped="10:00:12", ended="10:00:50")

    def test_right(self):
        run = api_off_run(self.late)
        self.assertEqual(("right", True, []), (run["verdict"], run["passed"], run["problems"]))

    def test_the_robot_must_have_stopped_during_the_mission(self):
        self.assertFalse(api_off_run(self.late, earlier=True)["passed"], "it must be exact")
        for stopped, passed in (("09:59:59", False), ("10:00:32", True), ("10:00:50", False)):
            with self.subTest(stopped):
                self.assertEqual(passed, api_off_run({**self.late, "stoppedAt": at(stopped)})["passed"])

    def test_no_final_diagnosis_or_a_wrong_one(self):
        self.assertFalse(api_off_run(self.late, diagnosed=None)["passed"])
        self.assertEqual("wrong", api_off_run({**self.late, "cause": "configuration"})["verdict"])

    def test_criteria(self):
        right, late = api_off_run(self.late), api_off_run(self.late, diagnosed=None)
        self.assertEqual(["pass"] * 3, statuses("obstacle-api-off", [right] * 10))
        self.assertEqual(["pass", "pass", "FAIL"], statuses("obstacle-api-off", [right] * 9 + [late]))

    def test_in_the_report_only_if_measured(self):
        others = dict.fromkeys(measure.SCENARIOS)
        self.assertNotIn("api-off", measure.report(others)[0])
        text, _ = measure.report({**others, "obstacle-api-off": result([api_off_run(self.late)] * 10)})
        self.assertIn("Diagnosis after starting the API, min / median / max: 8.50 / 8.50 / 8.50 s", text)

    def test_the_api_is_not_asked_while_it_is_off(self):
        class Off:
            api_off = True  # Without get(): asking would fail.
        measurement = measure.Measurement("obstacle", Off(), api_off=True)
        measurement.new_run(1)
        measurement.poll()
        self.assertEqual(0, measurement.run["apiErrors"])


class StartTests(unittest.TestCase):
    def test_waits_for_the_first_telemetry(self):
        class Robot(measure.System):
            def __init__(self):
                self.odometers = [None, None, 0.0]

            def get(self, path):
                return {"state": "Idle", "odometer": self.odometers.pop(0)}
        robot = Robot()
        with unittest.mock.patch("time.sleep"):
            robot.wait_for_robot()
        self.assertEqual([], robot.odometers)


class CriteriaTests(unittest.TestCase):
    def test_nine_of_ten(self):
        right, unknown = fault_run(incident()), fault_run(incident("unknown"))
        self.assertEqual(["pass"] * 3, statuses("obstacle", [right] * 9 + [unknown]))
        self.assertEqual(["FAIL", "pass", "pass"], statuses("obstacle", [right] * 8 + [unknown] * 2))

    def test_one_wrong_cause_is_too_many(self):
        self.assertEqual(["pass", "FAIL", "pass"],
                         statuses("obstacle", [fault_run(incident())] * 9 + [fault_run(incident("configuration"))]))

    def test_late_or_missing_incident(self):
        right = [fault_run(incident())] * 9
        self.assertEqual("FAIL", statuses("obstacle", right + [fault_run(incident(opened="10:00:40"))])[2])
        self.assertEqual("FAIL", statuses("obstacle", right + [fault_run()])[2])

    def test_few_runs_claim_nothing_but_can_fail(self):
        self.assertEqual(["not measured"] * 3, statuses("obstacle", [fault_run(incident())] * 9))
        self.assertEqual("FAIL", statuses("obstacle", [fault_run(incident("configuration"))])[1])
        self.assertEqual(["not measured"], statuses("normal", []))
        self.assertEqual(["pass"] * 3, statuses("obstacle", [fault_run(incident())], needed=1))

    def test_normal(self):
        self.assertEqual(["pass"], statuses("normal", [normal_run()] * 10))
        self.assertEqual(["FAIL"], statuses("normal", [normal_run()] * 9 + [normal_run(incident("unknown"))]))


class ReportTests(unittest.TestCase):
    def test_complete(self):
        runs = {scenario: result([fault_run(incident(cause), scenario=scenario, outcome=outcome)] * 10)
                for scenario, (cause, outcome) in measure.FAULTS.items()}
        text, met = measure.report({**runs, "normal": result([normal_run()] * 10)})
        self.assertTrue(met)
        self.assertIn("**Every criterion below was met.**", text)

    def test_different_images(self):
        other = {**result([]), "images": {"api": "sha256:" + "b" * 64}}
        text, _ = measure.report({"battery": result([]), "obstacle": other, "config": None, "normal": None})
        self.assertIn("differ between scenarios: api.", text)

    def test_missing_incomplete_and_failed(self):
        failed = fault_run(incident("unknown"), errors=["a | b\nc"], number=7)
        text, met = measure.report({"battery": None, "obstacle": result([failed]), "config": None, "normal": None})
        self.assertFalse(met)
        self.assertIn("Not measured: there is no `battery.json`.", text)
        self.assertIn("Incomplete: 1 of 10 runs", text)
        self.assertIn("- Run 7: a | b c", text)
        self.assertIn("- Run 7: cause unknown instead of obstacle", text)


class ReadingTests(unittest.TestCase):
    def detail(self, cause, status, ended=None):
        return {"id": "a", "cause": cause, "candidates": [], "ruleVersion": 1, "stoppedAt": at("10:00:00"),
                "stoppedEarlier": False, "openedAt": at("10:00:15"), "resolvedAt": None, "downtimeSeconds": None, "evidence": [],
                "mission": {"id": "m", "status": status, "endedAt": ended and at(ended), "reason": None}}

    def test_cause_at_opening(self):
        first = measure.describe(self.detail("unknown", "Active"), None)
        final = measure.describe(self.detail("obstacle", "Aborted", "10:00:30"), first)
        self.assertEqual(("unknown", "obstacle"), (final["causeAtOpening"], final["cause"]))
        self.assertIsNone(measure.describe(self.detail("obstacle", "Aborted", "10:00:30"), None)["causeAtOpening"])
        self.assertEqual("obstacle", measure.describe(self.detail("obstacle", "Aborted", "10:00:14"), None)["causeAtOpening"])

    def test_json_among_other_lines(self):
        self.assertEqual([{"a": 1}], measure.json_lines('robot is 0.02 m from the centre\n{"a": 1}\n3\n'))


if __name__ == "__main__":
    unittest.main()
