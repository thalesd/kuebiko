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
    public async Task<bool> IngestAsync(ContractMessage received, DateTimeOffset receivedAt, CancellationToken cancellation)
    {
        var translation = Adapter.Translate(registry.AdapterOf(received.RobotId), received);
        if (translation.Repeated)
            return false;
        using var activity = Observability.Activities.StartActivity($"ingest {received.Channel}");
        await using var database = await databases.CreateDbContextAsync(cancellation);

        var robot = registry.Find(received.RobotId) ?? new RobotSnapshot(received.RobotId);
        await SaveRobotAsync(database, robot, translation.State, cancellation);
        database.ProcessedMessages.Add(new()
        {
            MessageId = translation.Id, ReceivedAt = receivedAt,
            Topic = received.Topic, HeaderId = received.HeaderId, Timestamp = received.Timestamp,
        });
        var incidents = new List<(RobotMessage Message, Incident Incident)>();
        foreach (var message in translation.Messages)
        {
            var (after, changes, incident) = RobotMonitor.Process(robot, message, receivedAt, options.Value);
            robot = after;
            AddRecord(database, message, receivedAt);
            foreach (var change in changes)
                await SaveMissionAsync(database, message.RobotId, change, cancellation);
            if (incident is not null)
            {
                await SaveIncidentAsync(database, message.RobotId, incident, cancellation);
                incidents.Add((message, incident));
            }
        }
        await SaveRobotAsync(database, robot, translation.State, cancellation);
        await database.SaveChangesAsync(cancellation);
        registry.Set(robot, translation.State); // Only now: if saving failed, the message will be applied again.

        if (translation.Lost > 0)
        {
            Observability.LostMessages.Add(translation.Lost, new KeyValuePair<string, object?>("channel", received.Channel));
            logger.LogWarning("{Lost} messages lost on {Topic} before number {HeaderId}",
                translation.Lost, received.Topic, received.HeaderId);
        }
        if (translation.Messages.Length > 0)
            await notifier.RobotChangedAsync(robot);
        foreach (var (message, incident) in incidents)
        {
            Report(message, incident);
            await notifier.IncidentChangedAsync(message.RobotId, incident, isNew: incident.Id == message.Id);
        }
        return true;
    }

    private static async Task SaveRobotAsync(
        OperationsContext database, RobotSnapshot robot, AdapterState adapter, CancellationToken cancellation)
    {
        var row = await database.Robots.FindAsync([robot.Id], cancellation);
        if (row is null)
            database.Robots.Add(row = new() { Id = robot.Id, Snapshot = "" });
        row.Snapshot = robot.ToJson();
        row.Adapter = adapter.ToJson();
    }

    private static async Task SaveIncidentAsync(
        OperationsContext database, string robotId, Incident incident, CancellationToken cancellation)
    {
        // The local ones first: one MQTT message may open an incident and change it.
        var row = database.Incidents.Local.FirstOrDefault(row => row.Id == incident.Id)
            ?? await database.Incidents.Include(row => row.Evidence)
                .SingleOrDefaultAsync(row => row.Id == incident.Id, cancellation);
        if (row is null)
            database.Incidents.Add(row = new()
            {
                Id = incident.Id, RobotId = robotId, MissionId = incident.MissionId,
                StoppedAt = incident.StoppedAt, StoppedEarlier = incident.StoppedEarlier, OpenedAt = incident.OpenedAt,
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
        if (incident.Id == message.Id && !incident.StoppedEarlier)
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
