using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Kuebiko.Api.Ingestion;
using Microsoft.AspNetCore.SignalR;

namespace Kuebiko.Api;

/// <summary>Sends robotUpdated, incidentOpened and incidentUpdated. Clients send nothing.</summary>
public sealed class OperationsHub : Hub;

/// <summary>Tells the screen what changed, after it was saved. A failure here never affects the ingestion.</summary>
public sealed class OperationsNotifier(
    IHubContext<OperationsHub> hub, RobotRegistry registry, ILogger<OperationsNotifier> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    public Task RobotChangedAsync(RobotSnapshot robot) => SendAsync("robotUpdated", registry.Summarize(robot));

    public Task IncidentChangedAsync(string robotId, Incident incident, bool isNew) =>
        SendAsync(isNew ? "incidentOpened" : "incidentUpdated", IncidentSummary.From(robotId, incident));

    /// <summary>A robot goes offline by saying nothing, so no message announces it.</summary>
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var known = new Dictionary<string, RobotState>();
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stopping))
            foreach (var robot in registry.All)
            {
                var state = registry.StateOf(robot);
                if (known.TryGetValue(robot.Id, out var before) && before != state)
                    await RobotChangedAsync(robot);
                known[robot.Id] = state;
            }
    }

    private async Task SendAsync(string name, object body)
    {
        try
        {
            await hub.Clients.All.SendAsync(name, body);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not notify the screen");
        }
    }
}
