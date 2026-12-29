using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kuebiko.Api.Ingestion;

/// <summary>Saves a message and its effects in one transaction. Messages must come one at a time.</summary>
public sealed class Ingestor(
    IDbContextFactory<OperationsContext> databases, RobotRegistry registry, IOptions<DetectionOptions> options)
{
    /// <returns>False if the message had already been processed.</returns>
    public async Task<bool> IngestAsync(RobotMessage message, DateTimeOffset receivedAt, CancellationToken cancellation)
    {
        await using var database = await databases.CreateDbContextAsync(cancellation);
        if (await database.ProcessedMessages.AnyAsync(row => row.MessageId == message.Id, cancellation))
            return false;

        var before = registry.Find(message.RobotId) ?? new RobotSnapshot(message.RobotId);
        var (robot, changes) = RobotTracker.Apply(before, message, receivedAt, options.Value);

        database.ProcessedMessages.Add(new() { MessageId = message.Id, ReceivedAt = receivedAt });
        await SaveRobotAsync(database, robot, cancellation);
        AddRecord(database, message, receivedAt);
        foreach (var change in changes)
            await SaveMissionAsync(database, message.RobotId, change, cancellation);
        await database.SaveChangesAsync(cancellation);
        registry.Set(robot); // Only now: if saving failed, the message will be applied again.
        return true;
    }

    private static async Task SaveRobotAsync(OperationsContext database, RobotSnapshot robot, CancellationToken cancellation)
    {
        var row = await database.Robots.FindAsync([robot.Id], cancellation);
        if (row is null)
            database.Robots.Add(row = new() { Id = robot.Id });
        row.Connected = robot.Connected;
        row.LastSeenAt = robot.LastSeenAt;
        row.ActiveMissionId = robot.ActiveMissionId;
        row.MissionStartedAt = robot.MissionStartedAt;
        row.LastMissionId = robot.LastMissionId;
        row.Halted = robot.Halted;
    }

    private static async Task SaveMissionAsync(
        OperationsContext database, string robotId, MissionChange change, CancellationToken cancellation)
    {
        var row = await database.Missions.FindAsync([change.MissionId], cancellation);
        if (row is null)
            database.Missions.Add(row = new() { Id = change.MissionId, RobotId = robotId });
        if (change.Status == MissionStatus.Active)
        {
            row.StartedAt = change.At;
            return;
        }
        row.Status = change.Status;
        row.EndedAt = change.At;
        row.Reason = change.Reason;
    }

    private static void AddRecord(OperationsContext database, RobotMessage message, DateTimeOffset receivedAt)
    {
        switch (message)
        {
            case TelemetryMessage { Telemetry: var telemetry }:
                database.Telemetry.Add(new()
                {
                    MessageId = message.Id, RobotId = message.RobotId, Timestamp = message.Timestamp, ReceivedAt = receivedAt,
                    X = telemetry.Pose.X, Y = telemetry.Pose.Y, Yaw = telemetry.Pose.Yaw,
                    Odometer = telemetry.Odometer, LinearSpeed = telemetry.LinearSpeed,
                    BatteryPercent = telemetry.BatteryPercent, NearObstacleRatio = telemetry.NearObstacleRatio,
                    MissionId = telemetry.MissionId,
                });
                break;
            case EventMessage robotEvent:
                database.RobotEvents.Add(new()
                {
                    MessageId = message.Id, RobotId = message.RobotId, Timestamp = message.Timestamp, ReceivedAt = receivedAt,
                    Type = robotEvent.Type, MissionId = robotEvent.MissionId, Reason = robotEvent.Reason,
                });
                break;
            case ConfigMessage config:
                database.ConfigSnapshots.Add(new()
                {
                    MessageId = message.Id, RobotId = message.RobotId, Timestamp = message.Timestamp, ReceivedAt = receivedAt,
                    Hash = config.Hash, Values = config.ValuesJson,
                });
                break;
        }
    }
}
