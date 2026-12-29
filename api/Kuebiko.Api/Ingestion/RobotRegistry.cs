using System.Collections.Concurrent;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kuebiko.Api.Ingestion;

/// <summary>The robots as of the last message saved. Only the ingestor writes to it.</summary>
public sealed class RobotRegistry(IOptions<DetectionOptions> options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, RobotSnapshot> _robots = new();

    public IEnumerable<RobotSnapshot> All => _robots.Values.OrderBy(robot => robot.Id, StringComparer.Ordinal);

    public RobotSnapshot? Find(string id) => _robots.GetValueOrDefault(id);

    public RobotState StateOf(RobotSnapshot robot) => RobotTracker.StateAt(robot, clock.GetUtcNow(), options.Value);

    public void Set(RobotSnapshot robot) => _robots[robot.Id] = robot;

    public async Task RestoreAsync(OperationsContext database, CancellationToken cancellation)
    {
        foreach (var row in await database.Robots.AsNoTracking().ToListAsync(cancellation))
            Set(await RestoreAsync(database, row, cancellation));
    }

    private async Task<RobotSnapshot> RestoreAsync(OperationsContext database, RobotRow row, CancellationToken cancellation)
    {
        var robot = new RobotSnapshot(row.Id)
        {
            Connected = row.Connected,
            LastSeenAt = row.LastSeenAt,
            ActiveMissionId = row.ActiveMissionId,
            MissionStartedAt = row.MissionStartedAt,
            LastMissionId = row.LastMissionId,
            Halted = row.Halted,
        };
        var telemetry = database.Telemetry.AsNoTracking().Where(sample => sample.RobotId == row.Id);
        if (await telemetry.MaxAsync(sample => (DateTimeOffset?)sample.ReceivedAt, cancellation) is not { } newest)
            return robot;
        // Twice the window, so that the last sample before it is included.
        var window = options.Value.StoppedWindow;
        var since = newest - 2 * window;
        var recent = await telemetry.Where(sample => sample.ReceivedAt >= since)
            .OrderBy(sample => sample.ReceivedAt).ToListAsync(cancellation);
        foreach (var sample in recent)
            robot = robot with
            {
                Samples = RobotTracker.AddSample(robot.Samples, new(sample.Timestamp, sample.Odometer), window),
            };
        var last = recent[^1];
        return robot with
        {
            Telemetry = new(new(last.X, last.Y, last.Yaw), last.Odometer, last.LinearSpeed, last.BatteryPercent,
                last.NearObstacleRatio, last.MissionId),
        };
    }
}
