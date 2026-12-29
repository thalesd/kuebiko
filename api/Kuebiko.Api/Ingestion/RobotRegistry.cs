using System.Collections.Concurrent;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kuebiko.Api.Ingestion;

/// <summary>The robots as of the last message saved. Only the ingestor writes to it.</summary>
public sealed class RobotRegistry(IOptions<DetectionOptions> options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, RobotSnapshot> _robots = new();
    private readonly ConcurrentDictionary<string, AdapterState> _adapters = new();

    public IEnumerable<RobotSnapshot> All => _robots.Values.OrderBy(robot => robot.Id, StringComparer.Ordinal);

    public RobotSnapshot? Find(string id) => _robots.GetValueOrDefault(id);

    public RobotState StateOf(RobotSnapshot robot) => RobotTracker.StateAt(robot, clock.GetUtcNow(), options.Value);

    public RobotSummary Summarize(RobotSnapshot robot) => new(
        robot.Id, StateOf(robot), OfflineReasonOf(robot), robot.Telemetry?.BatteryPercent, robot.ActiveMissionId, robot.LastSeenAt,
        robot.OpenIncident is { } open ? new(open.Id, open.Cause, open.StoppedAt, open.StoppedEarlier) : null);

    public OfflineReason? OfflineReasonOf(RobotSnapshot robot) =>
        RobotTracker.OfflineReasonAt(robot, clock.GetUtcNow(), options.Value);

    public AdapterState AdapterOf(string id) => _adapters.GetValueOrDefault(id) ?? new();

    public void Set(RobotSnapshot robot, AdapterState adapter)
    {
        _robots[robot.Id] = robot;
        _adapters[robot.Id] = adapter;
    }

    public async Task RestoreAsync(OperationsContext database, CancellationToken cancellation)
    {
        foreach (var row in await database.Robots.AsNoTracking().ToListAsync(cancellation))
            Set(RobotSnapshot.FromJson(row.Snapshot), AdapterState.FromJson(row.Adapter));
    }
}
