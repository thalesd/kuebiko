# Reproducing the three faults

Measured on 2026-12-28 with ROS 2 Jazzy, Nav2 1.3.14 and the TurtleBot3 sandbox world, on Docker Engine
inside WSL2 without a GPU. Run every command inside WSL, from the repository root.

## Start and stop

```bash
docker compose --profile sim up -d --build --wait
docker compose --profile sim down
```

The first build downloads about 900 packages. After that the simulator was ready in 9 to 15 s.

The operator's screen is at http://127.0.0.1:5090. To also open Gazebo and RViz, on a Linux desktop or in WSL2 with WSLg:

```bash
docker compose -f compose.yaml -f compose.gui.yaml --profile sim up -d --build --wait
```

The windows are drawn by the CPU and slow the simulation down: do not measure with them open.

## Cause and undo a fault

`scripts/probe` sends one mission and prints what it measured. With `--fault` it causes the fault after
the robot has driven 0.5 m. `scripts/fault` causes or undoes a fault at any moment.

```bash
scripts/probe -- 0.0 2.0                          # normal mission
scripts/probe --fault 'config on' -- -2.0 -0.5    # mission with a fault
scripts/fault config off                          # undo it before the next mission
```

Goals `0.0 2.0` and `-2.0 -0.5` are both reachable; alternate them, since a robot already at its goal
succeeds at once. `--trace` prints one line per second.

| Fault | What `on` does | What `off` does |
|---|---|---|
| `obstacle` | Creates a ring of eight boxes, 0.5 m high, 0.60 m from the robot | Removes the ring |
| `config` | Sets `robot_radius` to 1.0 m in the local and global costmaps | Restores 0.22 m |
| `battery` | Sets the simulated level to 3%; the bridge then emits `battery_depleted` and cancels the mission | Sets it to 100% |

In the M0 runs below, `battery` only canceled the mission: the simulated battery arrived with the bridge, in M1.

## Watch the diagnosis

With the system running, the API reports each incident in its log and at http://127.0.0.1:5080/api/incidents.

```bash
docker compose logs -f --no-log-prefix api | grep Incident        # in a second terminal
curl -s "http://127.0.0.1:5080/api/incidents?status=open"
curl -s http://127.0.0.1:5080/api/incidents/<id>                  # evidence and telemetry around the stop
```

1. Drive one normal mission first. It gives the `config` rule a successful mission to compare with.
2. Drive a mission with the fault. The incident usually opens as `Unknown`, about 15 s after the robot stops, and gets
   its cause when Nav2 aborts. With `battery` the cause is immediate.
3. Undo the fault and drive another mission. The incident is resolved once the robot has driven 0.5 m.

For two faults at once, run `scripts/fault config on` in the second terminal while a mission with `obstacle on` has not
aborted yet (it takes 17 to 23 s). The cause must be `Unknown`, with both candidates in the evidence.

## Results with these values

Seven runs of each fault, spread over eight fresh simulators. Every mission driven after undoing a fault succeeded.

| | `obstacle` | `config` | `battery` |
|---|---|---|---|
| Mission outcome | 7/7 aborted | 7/7 aborted | 7/7 canceled |
| Nav2 error code | 208, no valid path | 208, no valid path | none |
| Fault to abort | 17 to 23 s | 55 to 56 s | immediate |
| `nearObstacleRatio` when the mission ended | 0.96 to 1.00 | 0.34 to 0.41 | 0.35 to 0.42 |

The symptom of `obstacle` and `config` is identical, down to the error code. The ratio separates them, with
the 0.8 limit well away from both groups. During normal missions the ratio peaked at 0.53.

This is a check that the faults repeat, not the 10-run acceptance measurement of M5.

## Why these values

- **Ring, not a square.** With a square of 0.45 to 0.55 m half size the planner kept finding a path, and the
  mission took over 3 minutes to abort with error 105 (no progress). We did not find out why. At 0.60 m the
  planner failed as intended, but the corners were over 1 m away and the ratio fell to 0.81.
- **0.60 m.** Rings of 0.65 and 0.70 m also aborted, with ratios down to 0.81.
- **Radius 1.0 m.** A radius of 0.6 m also aborted, but the robot kept moving for a while.

## What to know before M1

- **The map pose drifts while the robot is boxed in.** The boxes are not on the map, so localization slides
  although the robot is still. In six `obstacle` runs, the "less than 0.10 m in 15 s" rule fired before the
  abort in one using the map pose and in three using odometry. In the others the abort came first.
- **Recovery maneuvers move the robot.** Nav2 spins and backs up before aborting. In three of those six runs
  odometry shows movement about 10 s after the boxes appeared.
- **Stopping comes long before aborting.** With `config` the "no movement" rule fires about 40 s before the abort.
- **Laser readings of `inf`** did not matter in the runs with the final values: the room is closed and the laser
  reaches 20 m. They appeared in two early runs with square cages, unexplained.

## Known problems

Nav2 waited only 20 ms for its own components, so on a busy machine a healthy mission could abort within
seconds, with error code 0. It happened once while recording for M1. `sim/start.sh` now sets 1 s.

Nav2 can fail to start if a node takes over 2 s to configure, and it does not retry. It happened once, with
three simulators starting at the same moment. The container then shows as `unhealthy` and `up --wait` fails;
run `down` and `up` again. Starting simulators 8 s apart avoided it.
