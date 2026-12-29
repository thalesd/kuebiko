using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kuebiko.Api.Ingestion;

/// <summary>Saves a message and its effects in one transaction. Messages must come one at a time.</summary>
public sealed class Ingestor(
    IDbContextFactory<OperationsContext> databases, RobotRegistry registry, IOptions<DetectionOptions> options,
    OperationsNotifier notifier, ILogger<Ingestor> logger)
{
    /// <returns>False if the message had already been processed.</returns>
    public async Task<bool> IngestAsync(RobotMessage message, DateTimeOffset receivedAt, CancellationToken cancellation)
    {
        using var activity = Observability.Activities.StartActivity($"ingest {message.GetType().Name}");
        await using var database = await databases.CreateDbContextAsync(cancellation);
        if (await database.ProcessedMessages.AnyAsync(row => row.MessageId == message.Id, cancellation))
            return false;

        var before = registry.Find(message.RobotId) ?? new RobotSnapshot(message.RobotId);
        var (robot, changes, incident) = RobotMonitor.Process(before, message, receivedAt, options.Value);

        database.ProcessedMessages.Add(new() { MessageId = message.Id, ReceivedAt = receivedAt });
        await SaveRobotAsync(database, robot, cancellation);
        AddRecord(database, message, receivedAt);
        foreach (var change in changes)
            await SaveMissionAsync(database, message.RobotId, change, cancellation);
        if (incident is not null)
            await SaveIncidentAsync(database, message.RobotId, incident, cancellation);
        await database.SaveChangesAsync(cancellation);
        registry.Set(robot); // Only now: if saving failed, the message will be applied again.
        await notifier.RobotChangedAsync(robot);
        if (incident is not null)
        {
            Report(message, incident);
            await notifier.IncidentChangedAsync(message.RobotId, incident, isNew: incident.Id == message.Id);
        }
        return true;
    }

    private static async Task SaveRobotAsync(OperationsContext database, RobotSnapshot robot, CancellationToken cancellation)
    {
        var row = await database.Robots.FindAsync([robot.Id], cancellation);
        if (row is null)
            database.Robots.Add(new() { Id = robot.Id, Snapshot = robot.ToJson() });
        else
            row.Snapshot = robot.ToJson();
    }

    private static async Task SaveIncidentAsync(
        OperationsContext database, string robotId, Incident incident, CancellationToken cancellation)
    {
        var row = await database.Incidents.Include(row => row.Evidence)
            .SingleOrDefaultAsync(row => row.Id == incident.Id, cancellation);
        if (row is null)
            database.Incidents.Add(row = new()
            {
                Id = incident.Id, RobotId = robotId, MissionId = incident.MissionId,
                StoppedAt = incident.StoppedAt, OpenedAt = incident.OpenedAt,
            });
        row.ResolvedAt = incident.ResolvedAt;
        row.Cause = incident.Cause;
        row.RuleVersion = incident.RuleVersion;
        row.Evidence.Clear();
        row.Evidence.AddRange(incident.Evidence.Select(evidence => new IncidentEvidenceRow
        {
            Cause = evidence.Cause, Description = evidence.Description, Value = evidence.Value,
            Timestamp = evidence.At, MessageId = evidence.MessageId,
        }));
    }

    private void Report(RobotMessage message, Incident incident)
    {
        if (incident.ResolvedAt is not null)
        {
            logger.LogInformation("Incident {Incident} on {Robot} resolved after {Downtime:0.0} s, probable cause {Cause}",
                incident.Id, message.RobotId, incident.Downtime!.Value.TotalSeconds, incident.Cause);
            return;
        }
        if (incident.Id == message.Id)
            Observability.DetectionDelay.Record((incident.OpenedAt - incident.StoppedAt).TotalSeconds);
        logger.LogInformation("Incident {Incident} on {Robot} {Change}, stopped since {StoppedAt:HH:mm:ss} UTC, probable cause {Cause} {Evidence}",
            incident.Id, message.RobotId, incident.Id == message.Id ? "opened" : "diagnosed again", incident.StoppedAt, incident.Cause,
            string.Join("; ", incident.Evidence.Select(evidence => $"[{evidence.Cause}] {evidence.Description}: {evidence.Value}")));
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
