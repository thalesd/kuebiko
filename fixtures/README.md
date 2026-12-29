# Recordings

One JSON object per line: `offsetMs` since the recording started, `channel` (last part of the MQTT topic)
and `message`, exactly as published. `connection` and `config` come first because they are retained.

| File | Origin | Story after a first successful mission |
|---|---|---|
| `normal` | Simulator | A second successful mission |
| `battery` | Simulator | Battery runs out, mission canceled; then a successful mission |
| `obstacle` | Simulator | Boxes around the robot, mission aborted; removed, then a successful mission |
| `config` | Simulator | `robot_radius` set to 1.0 m, mission aborted; restored, then a successful mission |
| `config_and_obstacle` | Derived from `obstacle` | Both faults in the same mission |
| `disconnect` | Derived from `normal` | Connection lost during the second mission |
| `duplicate_messages` | Derived from `battery` | Every message delivered twice |

```bash
scripts/record obstacle                             # record again, with its rosbag (see bags/); logs in logs/
scripts/derive                                      # then rebuild the derived ones
FIXTURE=battery docker compose --profile fake up    # play one
curl http://127.0.0.1:5080/api/robots               # what the API makes of it
```

Replaying moves the timestamps to now and replaces the mission ids. `headerId` stays: with a newer timestamp, a number
that goes back means that the robot restarted.
