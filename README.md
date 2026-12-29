# Kuebiko

When a robot stops in the middle of a mission, Kuebiko tells an operator **that it stopped, since when, the probable
cause and the evidence**. It is named after the Japanese scarecrow god who cannot walk but knows everything that happens.

The robot is a simulated TurtleBot3 driven by Nav2. Three faults can be caused on purpose, and two of them look the
same from the outside: the planner finds no path, either because the robot is boxed in or because someone changed a
parameter. The diagnosis uses fixed rules and no AI. When the evidence points to more than one cause, or to none, the
answer is `unknown`: a wrong cause is worse than an admitted doubt.

![An incident with two candidate causes: the probable cause is unknown, and both show their evidence](docs/images/incident.png)

```
Gazebo + Nav2 (ROS 2)
        |
     bridge  --MQTT-->  Mosquitto  -->  .NET API  -->  PostgreSQL
                            ^              |
fake-robot (no ROS) --------+           SignalR
                                           |
                                       React screen
```

> **Do not expose this to a network.** There is no login. Every port is bound to `127.0.0.1` on purpose.

## Run it

You need Docker Engine with Compose, on Linux or inside WSL2. Run every command from the repository root.

**Without the simulator**, playing a recording of a real run in the simulator:

```bash
FIXTURE=obstacle docker compose --profile fake up --build
```

Open http://127.0.0.1:5090. The robot stops about 35 s into the recording. Other recordings are in
[fixtures/](fixtures/README.md).

**With the simulator.** The first build downloads about 900 packages.

```bash
docker compose --profile sim up -d --build --wait
scripts/probe -- 0.0 2.0                            # a normal mission
scripts/probe --fault 'obstacle on' -- -2.0 -0.5    # boxes appear around the robot
scripts/fault obstacle off                          # remove them
scripts/probe -- 0.0 2.0                            # driving again resolves the incident
```

The faults are `obstacle`, `config` and `battery`: see [docs/faults.md](docs/faults.md). To watch the robot in Gazebo
and RViz, which works on Linux with X11 and in WSL2 with WSLg:

```bash
docker compose -f compose.yaml -f compose.gui.yaml --profile sim up -d --build --wait
```

![Gazebo and RViz: on a mission, boxed in, driving again, and with a robot radius of 1 m](docs/images/simulator.png)

`docker compose --profile sim --profile fake down` stops everything; add `-v` to also delete the database.

## Results

Measured on the simulator, with the true cause known because a script provoked it:

| Scenario | Runs | Right cause | Wrong cause | Incident opened, median |
|---|---|---|---|---|
| `battery` | 10 | 10 | 0 | at once |
| `obstacle` | 10 | 10 | 0 | 14.5 s after the last movement |
| `config` | 10 | 10 | 0 | 15 s after the last movement |
| Normal missions | 10 | no incident in any | | |

One of the `obstacle` runs still counts as failed. Its diagnosis was right, but after the boxes were removed Nav2 found
no path and aborted the next mission too. The likely reason is that localization drifts while the robot is boxed in, so
Nav2 believed it was touching a pillar. The robot really was still stopped, and the incident stayed open until it moved.

These are 40 runs of one simulated robot in one room, with faults chosen in advance. They show that the rules do what
they were designed to do, not how they would do in a real operation. Every run is in [docs/results/](docs/results/README.md).

## Test and measure

```bash
scripts/test                     # unit, contract and integration tests, without the simulator
scripts/measure obstacle 10      # cause a fault 10 times in the simulator and check every diagnosis
scripts/measure report           # rebuild docs/results/README.md
```

## Where things are

| Path | What it is |
|---|---|
| [SPEC.md](SPEC.md) | The specification, in Portuguese |
| [contract/](contract/) | JSON Schemas of the MQTT messages, used by every component |
| [sim/](sim/), [bridge/](bridge/) | The simulator, its faults, and the translation from ROS 2 to MQTT |
| [fake-robot/](fake-robot/), [fixtures/](fixtures/README.md) | Recordings of real runs and the program that plays them |
| [api/](api/) | Ingestion, detection, diagnosis and queries. The rules are pure functions in `Detection/` |
| [web/](web/) | The operator's screen |
| [bags/](bags/README.md) | The same runs as rosbags, with the true cause of each fault |
| [docs/ai-log.md](docs/ai-log.md) | What was done by AI, and what people and tests had to correct |

To send traces, metrics and logs of the API to an OpenTelemetry collector, set `OTEL_EXPORTER_OTLP_ENDPOINT`.

MIT license.
