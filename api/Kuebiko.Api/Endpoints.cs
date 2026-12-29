using System.Text.Json;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Kuebiko.Api.Ingestion;
using Microsoft.EntityFrameworkCore;

namespace Kuebiko.Api;

public sealed record RobotSummary(
    string Id, RobotState State, double? BatteryPercent, Guid? MissionId, DateTimeOffset? LastSeenAt);

public sealed record RobotDetail(
    string Id, RobotState State, double? BatteryPercent, Guid? MissionId, DateTimeOffset? LastSeenAt,
    Pose? Pose, double? Odometer, double? LinearSpeed, double? NearObstacleRatio, RobotConfiguration? Configuration);

public sealed record RobotConfiguration(string Hash, DateTimeOffset Timestamp, JsonElement Values);

public sealed record Health(string Api, string Database, string Broker);

public static class Endpoints
{
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(2);

    public static void MapEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/robots", (RobotRegistry registry) => registry.All.Select(robot => new RobotSummary(
            robot.Id, registry.StateOf(robot), robot.Telemetry?.BatteryPercent, robot.ActiveMissionId, robot.LastSeenAt)));

        routes.MapGet("/api/robots/{id}", async (
            string id, RobotRegistry registry, OperationsContext database, CancellationToken cancellation) =>
        {
            if (registry.Find(id) is not { } robot)
                return Results.NotFound();
            var config = await database.ConfigSnapshots.AsNoTracking().Where(row => row.RobotId == id)
                .OrderByDescending(row => row.ReceivedAt).FirstOrDefaultAsync(cancellation);
            var telemetry = robot.Telemetry;
            return Results.Ok(new RobotDetail(
                robot.Id, registry.StateOf(robot), telemetry?.BatteryPercent, robot.ActiveMissionId, robot.LastSeenAt,
                telemetry?.Pose, telemetry?.Odometer, telemetry?.LinearSpeed, telemetry?.NearObstacleRatio,
                config is null ? null : new(config.Hash, config.Timestamp, JsonElement.Parse(config.Values))));
        });

        routes.MapGet("/health", async (OperationsContext database, MqttWorker worker, CancellationToken cancellation) =>
        {
            var databaseUp = await IsUpAsync(database, cancellation);
            var health = new Health("up", databaseUp ? "up" : "down", worker.Subscribed ? "up" : "down");
            return Results.Json(health, statusCode: databaseUp && worker.Subscribed ? 200 : 503);
        });
    }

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
