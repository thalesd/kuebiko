# AI usage log

| PR | Feito pela IA | Corrigido por humano | Pego por teste ou CI | Lição |
|---|---|---|---|---|
| M0 (direct to main) | Simulator image, fault injector, probe, `docs/faults.md` | Pending review | Probe reset localization on every run; boxes placed from a stale pose; Nav2 startup needed an initial pose | A plausible measurement ("0.00 m") can be a bug in the instrument |
| M1 (direct to main) | Contract, schemas, bridge, fake robot, recordings, rosbags, tests | Project owner decided that recovery maneuvers are not movement; asked where the logs were, and nothing was keeping them; asked for rosbags with the true cause | A recording went on without its recorder; Nav2 aborted a healthy mission because of a 20 ms timeout; every "offline" of a bridge had the same `messageId` | A script must check that what it depends on is alive, and keep its logs |
| M2 (direct to main) | API, database, robot state, tests; found that the M2 criterion would pass with a broken API | Project owner approved the new criterion and the split between M2, M3 and M4 | Restart test cut the recording short: the robot was already stopped before the abort | "It is stopped" does not say why: a test must wait for the exact fact it depends on |
| M3 (direct to main) | Incidents, diagnosis rules, evidence, routes, OpenTelemetry, tests | Pending review | Nothing in the rules; a fourth simulator at the same time did not start | Saving the whole snapshot with each message made a restart exact and removed code |
