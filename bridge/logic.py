"""Everything the bridge decides, without ROS or MQTT."""
import hashlib
import json
import math

# action_msgs/msg/GoalStatus
_RUNNING = {2, 3}  # executing, canceling
_FINISHED = {4: "succeeded", 5: "canceled", 6: "aborted"}


def heading(z, w):
    """Yaw of a rotation around the vertical axis, from -pi to pi. The schema refuses more than 3.1416."""
    return round(math.atan2(2 * w * z, 1 - 2 * z * z), 4)


class Laser:
    """Summary of the laser. Remembers each beam, to tell "too close to measure" from "nothing there"."""

    def __init__(self, near, too_close_margin):
        self._near, self._margin, self._last = near, too_close_margin, []

    def update(self, ranges, range_min, range_max):
        if len(self._last) != len(ranges):
            self._last = [None] * len(ranges)
        valid = near = too_close = 0
        for beam, distance in enumerate(ranges):
            if range_min <= distance <= range_max:  # False for NaN and infinity.
                self._last[beam] = distance
                valid += 1
                near += distance < self._near
            elif self._last[beam] is not None and self._last[beam] <= range_min + self._margin:
                too_close += 1
        known = valid + too_close
        return {"totalBeams": len(ranges), "validBeams": valid, "tooCloseBeams": too_close,
                "nearObstacleRatio": round((near + too_close) / known, 3) if known else None}


class Order:
    """The mission as VDA 5050 tells it: a graph with a start, an edge and a goal.

    An error stays until another mission starts, so that whoever arrives late still finds it.
    """

    def __init__(self):
        self.id, self._ended, self._reached, self._errors = "", False, False, []

    def apply(self, mission, change, reason=None):
        """Returns whether anything changed. `change` is one of MissionTracker, or "depleted"."""
        if change == "started":
            self.id, self._ended, self._reached, self._errors = mission, False, False, []
        elif mission != self.id or self._ended or self._errors:
            return False  # Replaced by another mission, or its end is already told.
        elif change == "aborted":
            self._fail("NODE_UNREACHABLE", "CRITICAL", f"Nav2 aborted the goal: {reason}")
        elif change == "depleted":
            self._fail("BATTERY_DEPLETED", "FATAL", "The battery ran out during the mission")
        else:
            self._ended, self._reached = True, change == "succeeded"
        return True

    def _fail(self, kind, level, description):
        self._errors = [{
            "errorType": kind, "errorLevel": level, "errorDescription": description,
            "errorReferences": [{"referenceKey": "nodeId", "referenceValue": "goal"},
                                {"referenceKey": "orderId", "referenceValue": self.id}]}]

    def body(self):
        ahead = bool(self.id) and not self._ended
        return {
            "orderId": self.id,
            "orderUpdateId": 0,
            "lastNodeId": "goal" if self._reached else "start" if self.id else "",
            "lastNodeSequenceId": 2 if self._reached else 0,
            "nodeStates": [{"nodeId": "goal", "sequenceId": 2, "released": True}] if ahead else [],
            "edgeStates": [{"edgeId": "start-goal", "sequenceId": 1, "released": True}] if ahead else [],
            "errors": self._errors,
        }


class InputLost(Exception):
    """Something the bridge depends on is gone. What it would publish from now on could be false."""


class Inputs:
    """Checks that everything the bridge depends on arrives, and keeps arriving."""

    def __init__(self, names, start_timeout, timeout, now):
        self._seen = dict.fromkeys(names)
        self._start_timeout, self._timeout, self._started = start_timeout, timeout, now
        self._clock = None

    def seen(self, name, now):
        self._seen[name] = now

    def clock(self, stamp):
        """The simulated time goes back to zero with the simulator, and TF ignores data from the past."""
        if self._clock is not None and stamp < self._clock - 1:
            raise InputLost(f"the simulated clock went back from {self._clock:.1f} s to {stamp:.1f} s")
        self._clock = stamp

    def ready(self, now):
        """False while still waiting for the first data."""
        if missing := [name for name, at in self._seen.items() if at is None]:
            if now - self._started >= self._start_timeout:
                raise InputLost(f"never received in {self._start_timeout} s: {', '.join(missing)}")
            return False
        if silent := [name for name, at in self._seen.items() if now - at >= self._timeout]:
            raise InputLost(f"nothing new for {self._timeout} s: {', '.join(silent)}")
        return True


class Odometer:
    """Distance driven, without recovery maneuvers.

    Advances in steps so that jitter of a robot standing still never adds up.
    """

    def __init__(self, step):
        self.total, self._step, self._anchor = 0.0, step, None

    def update(self, x, y, recovering):
        """True if it advanced."""
        if self._anchor is None or recovering:
            self._anchor = (x, y)
            return False
        distance = math.dist(self._anchor, (x, y))
        if distance < self._step:
            return False
        self.total += distance
        self._anchor = (x, y)
        return True


class MissionTracker:
    """Turns the goal list that Nav2 publishes into mission transitions."""

    def __init__(self):
        self.active, self._running = None, set()

    def update(self, goals):
        transitions = []
        for mission, status in goals:
            if status in _RUNNING and mission not in self._running:
                self._running.add(mission)
                self.active = mission
                transitions.append((mission, "started"))
            elif status in _FINISHED and mission in self._running:
                self._running.remove(mission)
                if self.active == mission:
                    self.active = None
                transitions.append((mission, _FINISHED[status]))
        return transitions


class Battery:
    def __init__(self, level, idle_drain, moving_drain, depleted_at):
        self.level, self._idle, self._moving, self._depleted_at = level, idle_drain, moving_drain, depleted_at

    def tick(self, seconds, moving):
        self.level = max(0.0, self.level - seconds * (self._moving if moving else self._idle))

    @property
    def depleted(self):
        return self.level <= self._depleted_at


def abort_reason(code, text, names):
    if code == 0:
        return text or "no reason given by Nav2"
    reason = f"{names.get(code, 'UNKNOWN')} ({code})"
    return f"{reason}: {text}" if text else reason


def config_payload(values):
    ordered = dict(sorted(values.items()))
    canonical = json.dumps(ordered, separators=(",", ":"))
    return {"hash": hashlib.sha256(canonical.encode()).hexdigest(), "values": ordered}
