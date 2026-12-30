using System.Text.Json;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Kuebiko.Api.Ingestion;
using Microsoft.EntityFrameworkCore;

namespace Kuebiko.Api;

public sealed record RobotSummary(
    string Id, RobotState State, OfflineReason? OfflineReason, double? BatteryPercent, Guid? MissionId, DateTimeOffset? LastSeenAt,
    OpenIncident? OpenIncident);

public sealed record OpenIncident(Guid Id, Cause Cause, DateTimeOffset StoppedAt, bool StoppedEarlier);

public sealed record RobotDetail(
    string Id, RobotState State, OfflineReason? OfflineReason, double? BatteryPercent, Guid? MissionId, DateTimeOffset? LastSeenAt,
    Pose? Pose, double? Odometer, DateTimeOffset? LastMovedAt, double? LinearSpeed, double? NearObstacleRatio, RobotConfiguration? Configuration);

public sealed record RobotConfiguration(string Hash, DateTimeOffset Timestamp, JsonElement Values);

/// <param name="StoppedEarlier">It stopped at <paramref name="StoppedAt"/> or before: nobody was listening when its mission started.</param>
public sealed record IncidentSummary(
    Guid Id, string RobotId, Guid? MissionId, Cause Cause, DateTimeOffset StoppedAt, bool StoppedEarlier,
    DateTimeOffset OpenedAt, DateTimeOffset? ResolvedAt, double? DowntimeSeconds)
{
    public static IncidentSummary From(string robotId, Incident incident) => new(
        incident.Id, robotId, incident.MissionId, incident.Cause, incident.StoppedAt, incident.StoppedEarlier,
        incident.OpenedAt, incident.ResolvedAt, incident.Downtime?.TotalSeconds);
}

public sealed record IncidentPage(IReadOnlyList<IncidentSummary> Items, int Page, int PageSize, int Total);

/// <param name="Candidates">Every cause with evidence. More than one makes the probable cause unknown.</param>
public sealed record IncidentDetail(
    Guid Id, string RobotId, Cause Cause, IReadOnlyList<Cause> Candidates, int RuleVersion, DateTimeOffset StoppedAt,
    bool StoppedEarlier, DateTimeOffset OpenedAt, DateTimeOffset? ResolvedAt, double? DowntimeSeconds, IncidentMission? Mission,
    IReadOnlyList<EvidenceDetail> Evidence, IReadOnlyList<TelemetryPoint> Telemetry);

/// <param name="Source">The MQTT message that shows it. Null if it came with contract v1.</param>
public sealed record EvidenceDetail(
    Cause Cause, string Description, string Value, DateTimeOffset At, EvidenceSource? Source);

public sealed record EvidenceSource(string Topic, long HeaderId, DateTimeOffset Timestamp);

public sealed record IncidentMission(
    Guid Id, MissionStatus Status, string? Reason, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt);

public sealed record TelemetryPoint(
    DateTimeOffset At, double Odometer, double LinearSpeed, double BatteryPercent, double? NearObstacleRatio);

public sealed record Health(string Api, string Database, string Broker);

public static class Endpoints
{
    private const int MaxPageSize = 100;
    private static readonly TimeSpan AroundStop = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(2);

    public static void MapEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/robots", (RobotRegistry registry) => registry.All.Select(registry.Summarize));

        routes.MapGet("/api/robots/{id}", async (
            string id, RobotRegistry registry, OperationsContext database, CancellationToken cancellation) =>
        {
            if (registry.Find(id) is not { } robot)
                return Results.NotFound();
            var config = await database.ConfigSnapshots.AsNoTracking().Where(row => row.RobotId == id)
                .OrderByDescending(row => row.ReceivedAt).FirstOrDefaultAsync(cancellation);
            var telemetry = robot.Telemetry;
            return Results.Ok(new RobotDetail(
                robot.Id, registry.StateOf(robot), registry.OfflineReasonOf(robot), telemetry?.BatteryPercent, robot.ActiveMissionId,
                robot.LastSeenAt, telemetry?.Pose, telemetry?.Odometer, robot.LastMovedAt,
                telemetry?.LinearSpeed, telemetry?.NearObstacleRatio,
                config is null ? null : new(config.Hash, config.Timestamp, JsonElement.Parse(config.Values))));
        });

        routes.MapGet("/api/incidents", async (
            string? robotId, string? status, int? page, int? pageSize, OperationsContext database, CancellationToken cancellation) =>
        {
            var (number, size) = (page ?? 1, pageSize ?? 20);
            if (status is not (null or "open" or "resolved") || number is < 1 or > 1_000_000 || size is < 1 or > MaxPageSize)
                return Results.Problem(
                    $"status must be open or resolved, page at least 1 and pageSize from 1 to {MaxPageSize}", statusCode: 400);
            var incidents = database.Incidents.AsNoTracking()
                .Where(row => robotId == null || row.RobotId == robotId)
                .Where(row => status == null || (row.ResolvedAt == null) == (status == "open"));
            var total = await incidents.CountAsync(cancellation);
            var rows = await incidents.OrderByDescending(row => row.StoppedAt).ThenBy(row => row.Id)
                .Skip((number - 1) * size).Take(size).ToListAsync(cancellation);
            return Results.Ok(new IncidentPage([.. rows.Select(row => new IncidentSummary(row.Id, row.RobotId, row.MissionId,
                row.Cause, row.StoppedAt, row.StoppedEarlier, row.OpenedAt, row.ResolvedAt, Downtime(row)))], number, size, total));
        });

        routes.MapGet("/api/incidents/{id:guid}", async (
            Guid id, OperationsContext database, CancellationToken cancellation) =>
        {
            var row = await database.Incidents.AsNoTracking().Include(row => row.Evidence)
                .SingleOrDefaultAsync(row => row.Id == id, cancellation);
            if (row is null)
                return Results.NotFound();
            var mission = await database.Missions.AsNoTracking()
                .SingleOrDefaultAsync(mission => mission.Id == row.MissionId, cancellation);
            var (from, to) = (row.StoppedAt - AroundStop, row.StoppedAt + AroundStop);
            var telemetry = await database.Telemetry.AsNoTracking()
                .Where(sample => sample.RobotId == row.RobotId && sample.Timestamp >= from && sample.Timestamp <= to)
                .OrderBy(sample => sample.Timestamp)
                .Select(sample => new TelemetryPoint(sample.Timestamp, sample.Odometer, sample.LinearSpeed,
                    sample.BatteryPercent, sample.NearObstacleRatio))
                .ToListAsync(cancellation);
            var ids = row.Evidence.Select(item => item.MessageId).ToList();
            var sources = await database.ProcessedMessages.AsNoTracking()
                .Where(message => ids.Contains(message.MessageId) && message.Topic != null)
                .ToDictionaryAsync(message => message.MessageId, message => new EvidenceSource(
                    message.Topic!, message.HeaderId!.Value, message.Timestamp!.Value), cancellation);
            var evidence = row.Evidence.OrderBy(item => item.Id).Select(item => new EvidenceDetail(
                item.Cause, item.Description, item.Value, item.Timestamp, sources.GetValueOrDefault(item.MessageId))).ToList();
            return Results.Ok(new IncidentDetail(row.Id, row.RobotId, row.Cause,
                [.. evidence.Select(item => item.Cause).Distinct()], row.RuleVersion,
                row.StoppedAt, row.StoppedEarlier, row.OpenedAt, row.ResolvedAt, Downtime(row),
                mission is null ? null : new(mission.Id, mission.Status, mission.Reason, mission.StartedAt, mission.EndedAt),
                evidence, telemetry));
        });

        routes.MapGet("/health", async (OperationsContext database, MqttWorker worker, CancellationToken cancellation) =>
        {
            var databaseUp = await IsUpAsync(database, cancellation);
            var health = new Health("up", databaseUp ? "up" : "down", worker.Subscribed ? "up" : "down");
            return Results.Json(health, statusCode: databaseUp && worker.Subscribed ? 200 : 503);
        });
    }

    private static double? Downtime(IncidentRow row) => (row.ResolvedAt - row.StoppedAt)?.TotalSeconds;

    private static async Task<bool> IsUpAsync(OperationsContext database, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(HealthTimeout);
        try
        {
            return await database.Database.CanConnectAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return false;
        }
    }
}
