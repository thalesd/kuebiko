"""Everything the bridge decides, without ROS or MQTT."""
import hashlib
import json
import math

# action_msgs/msg/GoalStatus
_RUNNING = {2, 3}  # executing, canceling
_FINISHED = {4: "succeeded", 5: "canceled", 6: "aborted"}


def near_obstacle_ratio(ranges, range_min, near):
    valid = [r for r in ranges if r >= range_min]  # False for NaN; infinity means "nothing in range"
    return sum(r < near for r in valid) / len(valid) if valid else 0.0


class Odometer:
    """Distance driven, without recovery maneuvers.

    Advances in steps so that jitter of a robot standing still never adds up.
    """

    def __init__(self, step):
        self.total, self._step, self._anchor = 0.0, step, None

    def update(self, x, y, recovering):
        if self._anchor is None or recovering:
            self._anchor = (x, y)
            return
        distance = math.dist(self._anchor, (x, y))
        if distance >= self._step:
            self.total += distance
            self._anchor = (x, y)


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
