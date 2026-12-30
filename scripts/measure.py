"""Runs the scenarios and judges them. See scripts/measure, which starts it from the root of the repository."""
import argparse
import json
import os
import signal
import statistics
import subprocess
import sys
import tempfile
import time
import urllib.request
from contextlib import suppress
from datetime import datetime, timezone
from pathlib import Path

RESULTS = Path("docs/results")
ROBOT = "tb3-01"
RUNS = 10
GOALS = [("0.0", "2.0"), ("-2.0", "-0.5")]  # The robot starts at the second one.
FAULTS = {  # Fault: the cause the API must give, and how the mission must end.
    "battery": ("battery_depleted", "canceled"),
    "obstacle": ("obstacle", "aborted"),
    "config": ("configuration", "aborted"),
}
SCENARIOS = [*FAULTS, "normal"]
EVENT_LIMIT, STILL_LIMIT = 5.0, 20.0
API_OFF = "-api-off"  # Added to the name of a fault that happens while the API is off.
API_OFF_AFTER, API_BACK_LIMIT = 30, 30.0  # Seconds off after the mission ended, and to give the cause once started.
COAST_LIMIT = 3.0  # Seconds that a robot may still move after its mission ended.
MIN_METERS = 1.0  # The goals are 3.2 m apart. A robot already at its goal succeeds without moving.
MAX_RESTARTS = 3
START_TIMEOUT, PROBE_TIMEOUT = 240, 400
OVERRIDE = """services:
  api:
    ports: !override ["127.0.0.1::8080"]
"""


class Interrupted(BaseException):
    """Not an Exception, so that it is never recorded as the failure of a run."""


# --- Judging: pure functions ---

def seconds_between(start, end):
    return round((datetime.fromisoformat(end) - datetime.fromisoformat(start)).total_seconds(), 3)


def detection(incident):
    """Which limit applies to an incident, and how long it took to open."""
    ended = incident["missionEndedAt"]
    if ended and seconds_between(ended, incident["openedAt"]) >= 0:
        by, delay, limit = "event", seconds_between(ended, incident["openedAt"]), EVENT_LIMIT
    else:
        by, delay, limit = "no movement", seconds_between(incident["stoppedAt"], incident["openedAt"]), STILL_LIMIT
    return {"by": by, "seconds": delay, "limitSeconds": limit, "withinLimit": delay <= limit}


def fault_mission(run):
    return next((mission for mission in run["missions"] if mission["phase"] == "fault"), None)


def was_caused(scenario, mission):
    """The probe may end before the confirmation of `battery`, but nothing else cancels a mission."""
    return bool(mission) and (mission["fault"] is not None or (scenario == "battery" and mission["outcome"] == "canceled"))


def true_cause(scenario, run, incident):
    """The fault this script had caused when the incident opened, if any."""
    mission = fault_mission(run)
    if not was_caused(scenario, mission):
        return None
    since = mission["fault"]["at"] if mission["fault"] else mission["startedAt"]
    recovery = next((m["startedAt"] for m in run["missions"] if m["phase"] == "recovery"), None)
    if seconds_between(since, incident["openedAt"]) < 0:
        return None
    if recovery and seconds_between(recovery, incident["openedAt"]) >= 0:
        return None
    return FAULTS[scenario][0]


def judge(scenario, run):
    """Adds to the facts of a run what they mean. Anything unexpected is a problem, and a problem fails the run."""
    expected, fault_outcome = FAULTS.get(scenario, (None, None))
    problems = list(run["errors"])
    for mission in run["missions"]:
        wanted = fault_outcome if mission["phase"] == "fault" else "succeeded"
        if mission["outcome"] != wanted:
            problems.append(f"{mission['phase']} mission: {mission['outcome'] or 'no outcome'} instead of {wanted}"
                            + (f" ({mission['error']})" if mission["error"] else ""))
        elif mission["phase"] in ("normal", "reference") and (mission["metersDriven"] or 0) < MIN_METERS:
            problems.append(f"{mission['phase']} mission: proves nothing, the robot drove {mission['metersDriven']} m")

    for incident in run["incidents"]:
        incident["trueCause"] = true_cause(scenario, run, incident)
        incident["detection"] = detection(incident)
        if incident["resolvedAt"] is None:
            problems.append(f"incident {incident['id']} was not resolved")
    caused = [incident for incident in run["incidents"] if incident["trueCause"]]
    wrong = [i for i in run["incidents"] if i["cause"] not in ("unknown", i["trueCause"])]
    given = caused[-1]["cause"] if caused else None

    if scenario == "normal":
        verdict = "wrong" if wrong else "none"
        wanted_incidents = 0
    else:
        verdict = "wrong" if wrong else "none" if given is None else "unknown" if given == "unknown" else "right"
        wanted_incidents = 1
        if not was_caused(scenario, fault_mission(run)):
            problems.append("the fault was not caused")
        elif verdict in ("none", "unknown"):
            problems.append(f"{'no cause' if given is None else 'cause unknown'} instead of {expected}")
    problems += [f"wrong cause {i['cause']}, the true one is {i['trueCause'] or 'no fault'}" for i in wrong]
    if run.get("apiOffSeconds") is not None:
        if run["diagnosedAfterStart"] is None:
            problems.append(f"no final diagnosis {API_BACK_LIMIT:.0f} s after the API was started")
        # The probe saw the mission that the API did not.
        unseen = fault_mission(run)
        problems += [f"incident {i['id']} says that the robot stopped at {i['stoppedAt']}, and not during the mission"
                     for i in caused if i["stoppedEarlier"] or seconds_between(unseen["startedAt"], i["stoppedAt"]) < 0
                     or seconds_between(unseen["endedAt"], i["stoppedAt"]) > COAST_LIMIT]
    if len(run["incidents"]) != wanted_incidents:
        problems.append(f"{len(run['incidents'])} incidents instead of {wanted_incidents}")
    run.update(expectedCause=expected, givenCause=given, incidentsOpened=len(run["incidents"]),
               verdict=verdict, passed=not problems, problems=problems)
    return run


def detected_in_time(run):
    """A fault without an incident was not detected at all."""
    return (any(incident["trueCause"] for incident in run["incidents"])
            and all(incident["detection"]["withinLimit"] for incident in run["incidents"]))


def criteria(scenario, result, needed=RUNS):
    """(criterion, "pass" | "FAIL" | "not measured", detail). Few runs can fail a criterion, but never meet it."""
    runs = result["runs"] if result else []
    count, passed = len(runs), sum(run["passed"] for run in runs)

    def status(failed):
        return "FAIL" if failed else "pass" if count >= needed else "not measured"
    if scenario == "normal":
        return [(f"No incident in {RUNS} normal missions", status(passed < count),
                 f"{passed} of {count} missions succeeded without an incident")]
    wrong = sum(run["verdict"] == "wrong" for run in runs)
    if scenario.endswith(API_OFF):
        in_time = sum(run.get("diagnosedAfterStart") is not None for run in runs)
        limit = f"Final diagnosis within {API_BACK_LIMIT:.0f} s of starting the API"
    else:
        in_time = sum(map(detected_in_time, runs))
        limit = (f"Incident within {EVENT_LIMIT:.0f} s of an abort or a depleted battery, "
                 f"{STILL_LIMIT:.0f} s of the last movement")
    return [
        ("Right cause in at least 9 of 10 runs", status((count - passed) * 10 > max(count, needed)),
         f"{passed} of {count} runs with the right cause and nothing unexpected"),
        ("No wrong cause", status(wrong > 0), f"{wrong} wrong in {count} runs"),
        (limit, status(in_time < count), f"{in_time} of {count} runs"),
    ]


# --- Report ---

def spread(values):
    return f"{min(values):.2f} / {statistics.median(values):.2f} / {max(values):.2f} s" if values else "none"


def table(header, rows):
    # Texts from Nav2 and from commands may have anything in them.
    lines = [[" ".join(str(cell).split()).replace("|", "\\|") for cell in row] for row in rows]
    return ["| " + " | ".join(line) + " |" for line in [header, ["---"] * len(header), *lines]] + [""]


def run_row(run):
    main = fault_mission(run) or (run["missions"][-1] if run["missions"] else None)
    incidents = run["incidents"]

    def each(text):
        return "; ".join(map(text, incidents)) or "-"
    return [run["number"], main["outcome"] if main else "not performed", len(incidents),
            each(lambda i: i["causeAtOpening"] or "not seen"), each(lambda i: i["cause"]),
            each(lambda i: ", ".join(i["candidates"]) or "none"), each(lambda i: i["detection"]["by"]),
            each(lambda i: f"{i['detection']['seconds']:.2f} s"),
            each(lambda i: "unresolved" if i["downtimeSeconds"] is None else f"{i['downtimeSeconds']:.1f} s"),
            "passed" if run["passed"] else "FAILED"]


def scenario_report(scenario, result):
    lines = [f"## {scenario}", ""]
    if result is None:
        return lines + [f"Not measured: there is no `{scenario}.json`.", ""]
    runs, incidents = result["runs"], [incident for run in result["runs"] for incident in run["incidents"]]
    if len(runs) < RUNS:
        lines += [f"**Incomplete: {len(runs)} of {RUNS} runs.** No criterion is claimed.", ""]
    if result["interrupted"]:
        lines += ["The measurement was interrupted. The run it was in is in the file, as `unfinishedRun`.", ""]
    verdicts = [run["verdict"] for run in runs]
    delays = {by: [i["detection"]["seconds"] for i in incidents if i["detection"]["by"] == by]
              for by in ("event", "no movement")}
    if scenario.endswith(API_OFF):
        lines += [f"The API was off from before the mission until {API_OFF_AFTER} s after it ended. The delays in the table count "
                  "from when the API heard of the fault. The downtime counts from the last movement, as the robot gives it.", ""]
    if scenario == "normal":
        lines += [f"- Runs: {len(runs)}, of which {sum(run['passed'] for run in runs)} without an incident or any problem"]
    else:
        lines += [f"- Runs: {len(runs)}. Cause: {verdicts.count('right')} right, {verdicts.count('unknown')} unknown, "
                  f"{verdicts.count('wrong')} wrong, {verdicts.count('none')} without a diagnosis",
                  f"- Delay after an abort or a depleted battery, min / median / max: {spread(delays['event'])}",
                  f"- Delay after the last movement, min / median / max: {spread(delays['no movement'])}",
                  "- Downtime, min / median / max: "
                  + spread([i["downtimeSeconds"] for i in incidents if i["downtimeSeconds"] is not None])]
    if scenario.endswith(API_OFF):
        lines += ["- Diagnosis after starting the API, min / median / max: "
                  + spread([run["diagnosedAfterStart"] for run in runs if run.get("diagnosedAfterStart") is not None])]
    lines += [f"- Measured {result['date']} on commit `{result['gitCommit'][:12]}`"
              + (" **with uncommitted changes**" if result["gitDirty"] else "")
              + f", {result['cpuCount']} CPUs, {result['simulatorRestarts']} simulator restarts before the first run"
              + ("" if result["imagesBuilt"] else ", images not rebuilt"),
              "- Images: " + ", ".join(f"{name} `{image[7:19]}`" for name, image in result["images"].items()), ""]
    lines += table(["Run", "Mission", "Incidents", "Cause at opening", "Final cause", "Candidates", "Opened by",
                    "Delay", "Downtime", "Result"], map(run_row, runs))
    failures = [f"- Run {run['number']}: {' '.join(problem.split())}" for run in runs for problem in run["problems"]]
    failures += [f"- Run {run['number']}: incident opened {i['detection']['seconds']:.2f} s after the "
                 f"{'event' if i['detection']['by'] == 'event' else 'last movement'}, limit {i['detection']['limitSeconds']:.0f} s"
                 for run in runs for i in run["incidents"] if not i["detection"]["withinLimit"]]
    return lines + ["Failures:" if failures else "Failures: none.", "", *failures, *([""] if failures else [])]


def report(results):
    # Those with the API off are not in the acceptance criteria of the spec: they are here only if measured.
    scenarios = [*SCENARIOS, *(name for fault in FAULTS if results.get(name := fault + API_OFF))]
    rows = [[scenario, *row] for scenario in scenarios for row in criteria(scenario, results[scenario])]
    met = all(row[2] == "pass" for row in rows)
    lines = ["# Acceptance results", "",
             "Generated by `scripts/measure report` from the JSON files here, which have every run in full. "
             "No run was left out or repeated.", "",
             "**Every criterion below was met.**" if met else "**Not every criterion below was met.**", ""]
    lines += table(["Scenario", "Criterion", "Result", "Measured"], rows)
    commits = {result["gitCommit"] for result in results.values() if result}
    if len(commits) > 1:
        lines += ["The scenarios were measured on different commits.", ""]
    images = {image for result in results.values() if result for image in result["images"].items()}
    if changed := sorted({name for name, _ in images if sum(name == other for other, _ in images) > 1}):
        lines += [f"The ids of these images differ between scenarios: {', '.join(changed)}. Compose writes the name of the "
                  "project, which is different for each scenario, in every image it builds, so the contents may be the same.", ""]
    for scenario in scenarios:
        lines += scenario_report(scenario, results[scenario])
    return "\n".join(lines).rstrip() + "\n", met


# --- Measuring ---

def now():
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def output(*command, **options):
    return subprocess.run(command, check=True, text=True, capture_output=True, **options).stdout.strip()


def last_line(text):
    return (text.strip().splitlines() or ["no output"])[-1]


class System:
    """A compose project of its own, removed with its volumes at the end."""

    def __init__(self, scenario, directory):
        self.log = Path(f"logs/measure-{scenario}.log")
        self.log.parent.mkdir(exist_ok=True)
        self.log.write_text("")
        self.url = None
        self.api_off = False
        override, frozen = Path(directory, "override.yaml"), Path(directory, "compose.yaml")
        override.write_text(OVERRIDE)
        os.environ.update(COMPOSE_PROJECT_NAME=f"measure-{scenario}", COMPOSE_PROFILES="sim")
        # Resolved once: an edit to compose.yaml during a long measurement must not reach it, nor its cleanup.
        frozen.write_text(output("docker", "compose", "-f", "compose.yaml", "-f", str(override), "config"))
        os.environ["COMPOSE_FILE"] = str(frozen)

    def build(self):
        # With attestations, an image gets a new id every time, even if nothing in it changed.
        subprocess.run(["docker", "compose", "build", "-q", "sim", "bridge", "api"], check=True,
                       env={**os.environ, "BUILDX_NO_DEFAULT_ATTESTATIONS": "1"})

    def start(self):
        """Returns how many times it had to be restarted, and why it is not running, if so."""
        for restarts in range(MAX_RESTARTS + 1):
            self.remove()
            try:
                up = subprocess.run(["docker", "compose", "up", "-d", "--no-build", "--wait", "--wait-timeout",
                                     str(START_TIMEOUT), "api", "bridge"], text=True, capture_output=True)
                if up.returncode:
                    raise RuntimeError(last_line(up.stderr))
                self.url = "http://" + output("docker", "compose", "port", "api", "8080")
                self.wait_for_robot()
                return restarts, None
            except (RuntimeError, OSError, subprocess.CalledProcessError) as error:
                reason = str(error)
                print(f"the system did not start: {reason}", flush=True)
                self.save_logs()
        return restarts, reason

    def wait_for_robot(self):
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            with suppress(OSError):
                robot = self.get(f"/api/robots/{ROBOT}")
                # A robot is idle as soon as it is online, a moment before its first telemetry.
                if robot["state"] == "Idle" and robot["odometer"] is not None:
                    return
            time.sleep(1)
        raise RuntimeError("the API does not see an idle robot")

    def stop_api(self):
        self.api_off = True
        output("docker", "compose", "stop", "api")

    def start_api(self):
        output("docker", "compose", "start", "api")
        self.url = "http://" + output("docker", "compose", "port", "api", "8080")  # It may be another one.
        self.api_off = False

    def get(self, path):
        with urllib.request.urlopen(self.url + path, timeout=5) as response:
            return json.load(response)

    def images(self):
        ids = output("docker", "compose", "ps", "-aq").split()
        lines = output("docker", "inspect", "-f", '{{index .Config.Labels "com.docker.compose.service"}} {{.Image}}', *ids)
        return dict(sorted(line.split() for line in lines.splitlines()))

    def save_logs(self):
        with self.log.open("a") as log:
            subprocess.run(["docker", "compose", "logs", "--no-color", "--timestamps"], stdout=log, stderr=log,
                           start_new_session=True)

    def remove(self):
        # In a session of its own, or a second Ctrl+C would stop it halfway.
        return subprocess.run(["docker", "compose", "down", "-v", "-t", "5", "--remove-orphans"],
                              text=True, capture_output=True, start_new_session=True)


class Measurement:
    def __init__(self, scenario, system, api_off=False):
        self.scenario, self.system, self.api_off = scenario, system, api_off
        self.goal = 0
        self.known = set()  # Incidents of previous runs.
        self.run = None
        self.reference = None  # The run whose recovery mission is the reference of the next one.

    def new_run(self, number):
        self.run = {"number": number, "startedAt": now(), "referenceFromRun": None, "missions": [], "incidents": [],
                    "faultOff": None, "apiErrors": 0, "errors": []}
        return self.run

    def perform(self, number):
        run = self.new_run(number)
        try:
            (self.normal if self.scenario == "normal" else self.fault)()
        except Exception as error:  # Whatever it was, it is the result of this run.
            run["errors"].append(f"{type(error).__name__}: {error}")
        try:
            self.refresh()
        except (OSError, ValueError) as error:
            run["errors"].append(f"the API did not answer at the end of the run: {error}")
        self.known |= {incident["id"] for incident in run["incidents"]}
        run["endedAt"] = now()
        return judge(self.scenario, run)

    def normal(self):
        self.mission("normal")
        self.watch(EVENT_LIMIT)

    def fault(self):
        run, previous = self.run, self.reference
        self.reference = None
        if previous is None:
            if self.mission("reference")["outcome"] != "succeeded":
                self.watch(EVENT_LIMIT)
                raise RuntimeError("not performed, there is no successful mission to compare with")
        run["referenceFromRun"] = previous
        if self.system.get("/api/incidents?status=open")["total"]:
            raise RuntimeError("not performed, an incident was already open before the fault")

        if self.api_off:
            self.unseen_fault()
        else:
            self.mission("fault", self.scenario)
            if not self.watch(STILL_LIMIT + EVENT_LIMIT, self.is_diagnosed):
                run["errors"].append("no final diagnosis after the mission")
        off = subprocess.run(["scripts/fault", self.scenario, "off"], text=True, capture_output=True, timeout=60)
        run["faultOff"] = next(iter(json_lines(off.stdout)), None)
        if off.returncode:
            run["errors"].append(f"the fault was not undone: {last_line(off.stderr)}")
        self.watch(2)
        recovery = self.mission("recovery")
        resolved = self.watch(2 * EVENT_LIMIT, lambda: all(i["resolvedAt"] for i in run["incidents"]))
        self.watch(EVENT_LIMIT)  # Time for an incident that should not exist.
        if recovery["outcome"] == "succeeded" and resolved:
            self.reference = run["number"]

    def unseen_fault(self):
        stopped = time.monotonic()
        self.system.stop_api()
        try:
            self.mission("fault", self.scenario)
            time.sleep(API_OFF_AFTER)
        finally:
            started = time.monotonic()
            self.system.start_api()
        found = self.watch(API_BACK_LIMIT - (time.monotonic() - started), self.is_diagnosed)
        self.run.update(apiOffSeconds=round(started - stopped, 1),
                        diagnosedAfterStart=round(time.monotonic() - started, 1) if found else None)

    def is_diagnosed(self):
        # "canceled" is not final: the event of the abort may come after the telemetry without a mission.
        return any(i["missionStatus"] in ("aborted", "batterydepleted") for i in self.run["incidents"])

    def mission(self, phase, fault=None):
        x, y = GOALS[self.goal]
        mission = {"phase": phase, "goal": [float(x), float(y)], "startedAt": now(), "endedAt": None, "outcome": None,
                   "error": None, "metersDriven": None, "fault": None, "probe": None}
        self.run["missions"].append(mission)
        before = None if self.system.api_off else self.system.get(f"/api/robots/{ROBOT}")["odometer"]
        process = subprocess.Popen(["scripts/probe", *(["--fault", f"{fault} on"] if fault else []), "--", x, y],
                                   text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        deadline = time.monotonic() + PROBE_TIMEOUT
        try:
            while True:
                with suppress(subprocess.TimeoutExpired):
                    out, err = process.communicate(timeout=0.5)
                    break
                self.poll()
                if time.monotonic() > deadline:
                    raise RuntimeError(f"the probe did not end in {PROBE_TIMEOUT} s")
        finally:
            process.kill()
        mission["endedAt"] = now()
        for line in json_lines(out):
            mission["probe" if "outcome" in line else "fault"] = line
        if mission["probe"]:
            mission["outcome"] = mission["probe"]["outcome"]
            mission["error"] = mission["probe"]["error_msg"] or None
        else:
            mission["error"] = last_line(err)
        if mission["outcome"] == "succeeded":
            self.goal = 1 - self.goal
        self.watch(2)  # Telemetry comes once per second.
        if not self.system.api_off:
            after = self.system.get(f"/api/robots/{ROBOT}")["odometer"]
            mission["metersDriven"] = round(after - before, 2)
        return mission

    def watch(self, seconds, done=lambda: False):
        """Follows the incidents until `done`, or for all the time given."""
        deadline = time.monotonic() + seconds
        while True:
            self.poll()
            if done():
                self.poll()  # The API reads the incident before its mission: this one is surely from after the end.
                return True
            if time.monotonic() > deadline:
                return False
            time.sleep(0.5)

    def poll(self):
        if self.system.api_off:
            return
        try:
            self.refresh()
        except (OSError, ValueError):
            self.run["apiErrors"] += 1

    def refresh(self):
        seen = {incident["id"]: incident for incident in self.run["incidents"]}
        for item in self.system.get("/api/incidents?pageSize=100")["items"]:
            if item["id"] in self.known:
                continue
            seen[item["id"]] = describe(self.system.get(f"/api/incidents/{item['id']}"), seen.get(item["id"]))
        self.run["incidents"] = sorted(seen.values(), key=lambda incident: incident["openedAt"])


def describe(detail, earlier):
    """What is kept of an incident. Its first cause is known only if it was read before the mission ended."""
    mission = detail["mission"] or {}
    status, ended = (mission.get("status") or "").lower() or None, mission.get("endedAt")
    opened_by_event = ended and seconds_between(ended, detail["openedAt"]) >= 0
    first = earlier["causeAtOpening"] if earlier else None
    return {**{key: detail[key] for key in ("id", "cause", "candidates", "ruleVersion", "stoppedAt",
                                            "stoppedEarlier", "openedAt", "resolvedAt", "downtimeSeconds", "evidence")},
            "causeAtOpening": first or (detail["cause"] if status == "active" or opened_by_event else None),
            "missionId": mission.get("id"), "missionStatus": status, "missionEndedAt": ended,
            "missionReason": mission.get("reason")}


def json_lines(text):
    lines = []
    for line in text.splitlines():
        with suppress(ValueError):
            if isinstance(value := json.loads(line), dict):
                lines.append(value)
    return lines


def save(path, result):
    path.parent.mkdir(parents=True, exist_ok=True)
    partial = path.with_suffix(".partial")
    partial.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n")
    partial.replace(path)


def measure(scenario, count, api_off=False):
    label = scenario + API_OFF if api_off else scenario
    changes = output("git", "-c", "core.fileMode=false", "status", "--porcelain", "--", ".", ":!docs/results")
    build = os.environ.get("SKIP_BUILD") != "1"
    result = {"scenario": label, "date": now(), "gitCommit": output("git", "rev-parse", "HEAD"),
              "gitDirty": bool(changes), "images": {}, "imagesBuilt": build, "cpuCount": os.cpu_count(),
              "runsRequested": count, "simulatorRestarts": 0, "interrupted": False, "runs": []}
    path = RESULTS / f"{label}.json"
    with tempfile.TemporaryDirectory() as directory:
        system = System(label, directory)
        measurement = Measurement(scenario, system, api_off)
        try:
            if build:
                system.build()
            result["simulatorRestarts"], failure = system.start()
            if failure is None:
                result["images"] = system.images()
            for number in range(1, count + 1):
                if failure is None:
                    run = measurement.perform(number)
                else:
                    run = measurement.new_run(number)
                    run["errors"].append(f"not performed, the system did not start: {failure}")
                    judge(scenario, run)
                result["runs"].append(run)
                measurement.run = None
                save(path, result)
                print(f"{label} run {number}/{count}: {'passed' if run['passed'] else 'FAILED'}, cause {run['givenCause']}"
                      + "".join(f"\n  {problem}" for problem in run["problems"]), flush=True)
        except Interrupted:
            if result["runs"] or measurement.run:  # Otherwise it would only replace earlier results with nothing.
                result["interrupted"], result["unfinishedRun"] = True, measurement.run
                save(path, result)
            raise
        finally:
            for name in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
                signal.signal(name, signal.SIG_IGN)
            system.save_logs()
            removed = system.remove()
            if removed.returncode:
                print(f"containers may be left behind: {removed.stderr}", file=sys.stderr)
    rows = criteria(label, result, needed=count)
    for criterion, status, detail in rows:
        print(f"{status}: {criterion} ({detail})")
    if count < RUNS:
        print(f"This is a trial: a criterion takes {RUNS} runs.")
    return all(status == "pass" for _, status, _ in rows)


def write_report():
    results = {}
    for scenario in [*SCENARIOS, *(fault + API_OFF for fault in FAULTS)]:
        path = RESULTS / f"{scenario}.json"
        results[scenario] = json.loads(path.read_text()) if path.exists() else None
    text, met = report(results)
    RESULTS.mkdir(parents=True, exist_ok=True)
    (RESULTS / "README.md").write_text(text)
    print(f"{RESULTS / 'README.md'}: {'every criterion met' if met else 'not every criterion met'}")
    return met


def main():
    parser = argparse.ArgumentParser(prog="scripts/measure")
    parser.add_argument("what", choices=[*SCENARIOS, "report"])
    parser.add_argument("runs", nargs="?", type=int, default=RUNS)
    parser.add_argument("--api-off", action="store_true", help="the fault happens while the API is off")
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("runs must be at least 1")
    if args.api_off and args.what not in FAULTS:
        parser.error("--api-off needs a fault")

    def interrupt(number, _):
        raise Interrupted(number)
    for name in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
        signal.signal(name, interrupt)
    try:
        sys.exit(0 if (write_report() if args.what == "report" else measure(args.what, args.runs, args.api_off)) else 1)
    except Interrupted as signaled:
        sys.exit(128 + signaled.args[0])


if __name__ == "__main__":
    main()
