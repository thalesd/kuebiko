# AI usage log

| PR | Feito pela IA | Corrigido por humano | Pego por teste ou CI | Lição |
|---|---|---|---|---|
| M0 (direct to main) | Simulator image, fault injector, probe, `docs/faults.md` | Pending review | Probe reset localization on every run; boxes placed from a stale pose; Nav2 startup needed an initial pose | A plausible measurement ("0.00 m") can be a bug in the instrument |
| M1 (direct to main) | Contract, schemas, bridge, fake robot, recordings, rosbags, tests | Project owner decided that recovery maneuvers are not movement; asked where the logs were, and nothing was keeping them; asked for rosbags with the true cause | A recording went on without its recorder; Nav2 aborted a healthy mission because of a 20 ms timeout; every "offline" of a bridge had the same `messageId` | A script must check that what it depends on is alive, and keep its logs |
