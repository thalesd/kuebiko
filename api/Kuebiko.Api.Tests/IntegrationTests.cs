using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using MQTTnet.Protocol;

namespace Kuebiko.Api.Tests;

/// <summary>The whole API with a real broker and a real database, which scripts/test starts.</summary>
public sealed class IntegrationTests : IAsyncLifetime
{
    private static readonly string? Database = Environment.GetEnvironmentVariable("TEST_DATABASE");
    private static readonly string Broker = Environment.GetEnvironmentVariable("TEST_MQTT_HOST") ?? "localhost";
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _robotId = $"test-{Guid.NewGuid():n}";
    private readonly string _clientId = $"api-{Guid.NewGuid():n}";
    private readonly IMqttClient _robot = new MqttClientFactory().CreateMqttClient();

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(Database is null, "needs a broker and a database: run scripts/test");
        await _robot.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(Broker, 1883).Build());
    }

    public ValueTask DisposeAsync()
    {
        _robot.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Normal_recording_goes_through_idle_and_navigating_and_is_saved()
    {
        await using var api = await StartApiAsync();
        var records = Fixture.LoadAs("normal", _robotId);
        var transitions = records.Transitions();
        var from = 0;
        var expected = RobotState.Idle;
        foreach (var transition in transitions)
        {
            var to = records.IndexOf(transition);
            await PublishAsync(records[from..to]);
            await WaitForStateAsync(api, expected);
            expected = expected == RobotState.Idle ? RobotState.Navigating : RobotState.Idle;
            from = to;
        }
        await PublishAsync(records[from..]);
        await WaitForStateAsync(api, RobotState.Idle);

        await WaitForAsync(api, database => database.Telemetry.CountAsync(row => row.RobotId == _robotId), Count<TelemetryMessage>(records));
        await using var database = OpenDatabase(api);
        var missions = await database.Missions.Where(row => row.RobotId == _robotId).ToListAsync(Cancellation);
        Assert.Equal(2, missions.Count);
        Assert.All(missions, mission =>
        {
            Assert.Equal(MissionStatus.Succeeded, mission.Status);
            Assert.True(mission.EndedAt > mission.StartedAt);
        });
        Assert.False(await database.Incidents.AnyAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(4, await database.RobotEvents.CountAsync(row => row.RobotId == _robotId, Cancellation));

        var robot = await api.CreateClient().GetFromJsonAsync<RobotDetail>($"/api/robots/{_robotId}", Json, Cancellation);
        Assert.Equal((double)records.Last(record => record.Channel == "sensors").Message["odometer"]!, robot!.Odometer);
        Assert.Equal((double)records.Last(record => record.Channel == "state").Message["powerSupply"]!["stateOfCharge"]!,
            robot.BatteryPercent);
        Assert.Null(robot.OfflineReason);
        Assert.Equal(0.22, robot.Configuration!.Values.GetProperty("local_costmap.robot_radius").GetDouble());
    }

    [Fact]
    public async Task Repeated_messages_are_saved_once()
    {
        await using var api = await StartApiAsync();
        var records = Fixture.LoadAs("duplicate_messages", _robotId);
        await PublishAsync(records);
        await PublishAsync([Fixture.LoadAs("disconnect", _robotId)[^1]]); // The last to be processed.
        await WaitForStateAsync(api, RobotState.Offline);

        await using var database = OpenDatabase(api);
        Assert.Equal(OfflineReason.ConnectionLost,
            (await api.CreateClient().GetFromJsonAsync<RobotDetail>($"/api/robots/{_robotId}", Json, Cancellation))!.OfflineReason);
        Assert.Equal(Count<TelemetryMessage>(records), await database.Telemetry.CountAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(Count<EventMessage>(records), await database.RobotEvents.CountAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(Count<ConfigMessage>(records), await database.ConfigSnapshots.CountAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(
            [MissionStatus.Succeeded, MissionStatus.BatteryDepleted, MissionStatus.Succeeded],
            await database.Missions.Where(row => row.RobotId == _robotId).OrderBy(row => row.StartedAt)
                .Select(row => row.Status).ToListAsync(Cancellation));
        Assert.Equal(1, await database.Incidents.CountAsync(row => row.RobotId == _robotId, Cancellation));
    }

    [Fact]
    public async Task Restart_keeps_the_state_and_learns_what_happened_in_the_meantime()
    {
        var records = Fixture.LoadAs("obstacle", _robotId);
        var aborted = records.IndexOf(records.Transitions()[3]);
        var restarted = records.IndexOf(records.Transitions()[4]);
        var before = RobotSamples(records[..aborted]);
        await using (var api = await StartApiAsync())
        {
            await PublishAsync(records[..(aborted + 1)]);
            // The robot is stopped for lack of movement before the abort, so the state is not enough.
            await WaitForAsync(api, database => database.Missions.CountAsync(
                row => row.RobotId == _robotId && row.Status == MissionStatus.Aborted), 1);
            await WaitForStateAsync(api, RobotState.Stopped);
        }
        await using (var api = await StartApiAsync())
        {
            await WaitForStateAsync(api, RobotState.Stopped);
            var robot = api.Services.GetRequiredService<Ingestion.RobotRegistry>().Find(_robotId)!;
            Assert.Equal(before, robot.Samples);
        }
        await PublishAsync([records[restarted]]); // Nobody is listening now, and the broker does not keep it.
        await using (var api = await StartApiAsync())
        {
            await PublishAsync(records[(restarted + 1)..NextTelemetry(records, records.FindIndex(restarted + 1, IsState))]);
            await WaitForStateAsync(api, RobotState.Navigating);
        }
    }

    [Theory]
    [InlineData("battery", "battery_depleted", "battery_depleted")]
    [InlineData("obstacle", "obstacle", "obstacle")]
    [InlineData("config", "configuration", "configuration")]
    [InlineData("config_and_obstacle", "unknown", "configuration,obstacle")]
    public async Task Fault_is_diagnosed_across_restarts_and_resolved(string fixture, string cause, string candidates)
    {
        var records = Fixture.LoadAs(fixture, _robotId);
        var failed = records.IndexOf(records.Transitions()[3]);
        Guid id;
        await using (var api = await StartApiAsync())
        {
            await PublishAsync(records[..failed]);
            await WaitForAsync(api, database => database.Telemetry.CountAsync(row => row.RobotId == _robotId),
                Count<TelemetryMessage>(records[..failed]));
        }
        await PublishAsync([records[failed]]); // Nobody is listening now, and the broker does not keep it.
        await using (var api = await StartApiAsync())
        {
            await PublishAsync([records[failed]]); // The error is still there in the next state.
            await WaitForAsync(api, database => database.RobotEvents.CountAsync(row => row.RobotId == _robotId), 4);
            var open = await GetAsync($"/api/incidents?robotId={_robotId}&status=open", api);
            Assert.Equal(1, open.GetProperty("total").GetInt32());
            Assert.Equal(cause, open.GetProperty("items")[0].GetProperty("cause").GetString());
            id = open.GetProperty("items")[0].GetProperty("id").GetGuid();
        }
        await using (var api = await StartApiAsync())
        {
            await PublishAsync(records[(failed + 1)..]);
            await WaitForAsync(api, database => database.Incidents.CountAsync(
                row => row.RobotId == _robotId && row.ResolvedAt != null), 1);
            Assert.Equal(0, (await GetAsync($"/api/incidents?robotId={_robotId}&status=open", api)).GetProperty("total").GetInt32());

            var incident = await GetAsync($"/api/incidents/{id}", api);
            Assert.Equal(cause, incident.GetProperty("cause").GetString());
            Assert.Equal(candidates, string.Join(',', incident.GetProperty("candidates").EnumerateArray()));
            Assert.InRange(incident.GetProperty("downtimeSeconds").GetDouble(), 1, 90);
            Assert.Equal(records[failed].OrderId, incident.GetProperty("mission").GetProperty("id").GetString());
            Assert.False(incident.GetProperty("stoppedEarlier").GetBoolean());

            var sources = records.Select(record => (record.Topic, record.HeaderId)).ToHashSet();
            Assert.All(incident.GetProperty("evidence").EnumerateArray().Select(evidence => evidence.GetProperty("source")),
                source => Assert.Contains((source.GetProperty("topic").GetString()!, source.GetProperty("headerId").GetInt64()), sources));
            var stoppedAt = incident.GetProperty("stoppedAt").GetDateTimeOffset();
            var times = incident.GetProperty("telemetry").EnumerateArray()
                .Select(point => point.GetProperty("at").GetDateTimeOffset()).ToList();
            Assert.Contains(times, at => at < stoppedAt);
            Assert.Contains(times, at => at > stoppedAt);
            Assert.All(times, at => Assert.InRange(at, stoppedAt.AddSeconds(-60), stoppedAt.AddSeconds(60)));
        }
    }

    [Theory]
    [InlineData("battery", "battery_depleted")]
    [InlineData("obstacle", "obstacle")]
    [InlineData("config", "configuration")]
    public async Task Fault_while_nobody_listens_is_found_afterwards(string fixture, string cause)
    {
        long lost = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, self) =>
        {
            if (instrument.Name == "kuebiko.messages.lost")
                self.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref lost, value));
        listener.Start();

        var records = Fixture.LoadAs(fixture, _robotId);
        var (started, failed) = (records.IndexOf(records.Transitions()[2]), records.IndexOf(records.Transitions()[3]));
        await using (var api = await StartApiAsync())
        {
            await PublishAsync(records[..started]);
            await WaitForAsync(api, database => database.Telemetry.CountAsync(row => row.RobotId == _robotId),
                Count<TelemetryMessage>(records[..started]));
        }
        Assert.Equal(0, lost);
        await PublishAsync(records[started..failed]); // Nobody is listening: only the configuration is kept.
        await using (var api = await StartApiAsync())
        {
            await PublishAsync(records[failed..NextTelemetry(records, failed)]);
            await WaitForAsync(api, database => database.Incidents.CountAsync(row => row.RobotId == _robotId), 1);
            var open = (await GetAsync($"/api/incidents?robotId={_robotId}&status=open", api)).GetProperty("items")[0];
            Assert.Equal(cause, open.GetProperty("cause").GetString());
            // As the robot says, and not from when the API came back.
            Assert.False(open.GetProperty("stoppedEarlier").GetBoolean());
            Assert.Equal((DateTimeOffset)records[..NextTelemetry(records, failed)].Last(record => record.Channel == "sensors").Message["lastMovedAt"]!,
                open.GetProperty("stoppedAt").GetDateTimeOffset());
            var mission = (await GetAsync($"/api/incidents/{open.GetProperty("id").GetGuid()}", api)).GetProperty("mission");
            Assert.Equal(records[failed].OrderId, mission.GetProperty("id").GetString());
        }
        Assert.True(lost > 0);
    }

    [Fact]
    public async Task Screen_is_told_of_everything_without_asking()
    {
        await using var api = await StartApiAsync();
        var received = new ConcurrentQueue<(string Name, JsonElement Body)>();
        await using var screen = new HubConnectionBuilder().WithUrl(
            new Uri(api.Server.BaseAddress, "/hubs/operations"),
            connection => connection.HttpMessageHandlerFactory = _ => api.Server.CreateHandler()).Build();
        foreach (var name in new[] { "robotUpdated", "incidentOpened", "incidentUpdated" })
            screen.On<JsonElement>(name, body => received.Enqueue((name, body)));
        await screen.StartAsync(Cancellation);

        await PublishAsync(Fixture.LoadAs("obstacle", _robotId));
        await UntilAsync(() => Task.FromResult(received.Any(call => call.Name == "incidentUpdated"
            && call.Body.GetProperty("resolvedAt").ValueKind != JsonValueKind.Null)), () => $"never told of the resolution, only {string.Join(',', received.Select(call => call.Name).CountBy(name => name))}");

        var incidents = received.Where(call => call.Name != "robotUpdated").ToList();
        Assert.Equal(["incidentOpened", "incidentUpdated", "incidentUpdated"], incidents.Select(call => call.Name));
        Assert.Equal(["unknown", "obstacle", "obstacle"], incidents.Select(call => call.Body.GetProperty("cause").GetString()));
        var id = incidents[0].Body.GetProperty("id").GetGuid();
        Assert.Contains(received, call => call.Name == "robotUpdated"
            && call.Body.GetProperty("state").GetString() == "Stopped"
            && call.Body.GetProperty("openIncident").GetProperty("id").GetGuid() == id);

        // Silence is not a message, but the screen must learn of it: the telemetry timeout is 10 s.
        await UntilAsync(() => Task.FromResult(received.Last(call => call.Name == "robotUpdated")
            .Body.GetProperty("state").GetString() == "Offline"), () => "never told that the robot went silent", seconds: 13);
    }

    [Theory]
    [InlineData("/api/incidents?status=closed", HttpStatusCode.BadRequest)]
    [InlineData("/api/incidents?page=0", HttpStatusCode.BadRequest)]
    [InlineData("/api/incidents?pageSize=101", HttpStatusCode.BadRequest)]
    [InlineData("/api/incidents/00000000-0000-0000-0000-000000000000", HttpStatusCode.NotFound)]
    public async Task Bad_incident_request_is_refused(string path, HttpStatusCode expected)
    {
        await using var api = await StartApiAsync();
        Assert.Equal(expected, (await api.CreateClient().GetAsync(path, Cancellation)).StatusCode);
    }

    [Fact]
    public async Task Invalid_message_does_not_block_the_next_ones()
    {
        await using var api = await StartApiAsync();
        await _robot.PublishStringAsync($"vda5050/v3/ROBOTIS/{_robotId}/state", "not json", MqttQualityOfServiceLevel.AtLeastOnce,
            cancellationToken: Cancellation);
        // Valid for the contract, but PostgreSQL does not store this character.
        var records = Fixture.LoadAs("obstacle", _robotId);
        var aborted = Fixture.LoadAs("obstacle", _robotId).Transitions()[3];
        aborted.Message["errors"]![0]!["errorDescription"] = "\0";
        await PublishAsync([aborted]);
        await PublishAsync(records[..NextTelemetry(records, records.FindIndex(IsState))]);
        await WaitForStateAsync(api, RobotState.Idle);
    }

    [Fact]
    public async Task Unknown_robot_is_not_found()
    {
        await using var api = await StartApiAsync();
        var response = await api.CreateClient().GetAsync("/api/robots/nobody", Cancellation);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static OdometerSample[] RobotSamples(List<Recorded> records)
    {
        var options = new DetectionOptions();
        var robot = new RobotSnapshot("");
        foreach (var message in records.Translate().SelectMany(item => item.Translation.Messages))
            robot = RobotTracker.Apply(robot, message, DateTimeOffset.UnixEpoch, options).Robot;
        return [.. robot.Samples];
    }

    private static int Count<T>(List<Recorded> records) =>
        records.Translate().Sum(item => item.Translation.Messages.OfType<T>().Count());

    private static bool IsState(Recorded record) => record.Channel == "state";

    /// <summary>Where to cut the recording so that the state in this place is followed by one telemetry.</summary>
    private static int NextTelemetry(List<Recorded> records, int state) =>
        records.FindIndex(state, record => record.Channel == "visualization"
            && (long)record.Message["referenceStateHeaderId"]! >= records[state].HeaderId) + 1;

    private static Task<JsonElement> GetAsync(string path, WebApplicationFactory<Program> api) =>
        api.CreateClient().GetFromJsonAsync<JsonElement>(path, Cancellation);

    private async Task<WebApplicationFactory<Program>> StartApiAsync()
    {
        var api = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
            .UseSetting("ConnectionStrings:Operations", Database)
            .UseSetting("Mqtt:Host", Broker)
            .UseSetting("Mqtt:ClientId", _clientId));
        var client = api.CreateClient();
        await UntilAsync(async () => (await client.GetAsync("/health", Cancellation)).IsSuccessStatusCode, () => "not healthy");
        return api;
    }

    private async Task PublishAsync(List<Recorded> records)
    {
        foreach (var record in records)
            await _robot.PublishAsync(new MqttApplicationMessageBuilder()
                .WithTopic(record.Topic)
                .WithPayload(record.Body)
                .WithQualityOfServiceLevel(record.Channel is "connection" or "config"
                    ? MqttQualityOfServiceLevel.AtLeastOnce : MqttQualityOfServiceLevel.AtMostOnce)
                .WithRetainFlag(record.Channel is "connection" or "config")
                .Build(), Cancellation);
    }

    private async Task WaitForStateAsync(WebApplicationFactory<Program> api, RobotState expected)
    {
        var client = api.CreateClient();
        RobotState? state = null;
        await UntilAsync(async () =>
        {
            var robots = await client.GetFromJsonAsync<RobotSummary[]>("/api/robots", Json, Cancellation);
            state = robots!.SingleOrDefault(robot => robot.Id == _robotId)?.State;
            return state == expected;
        }, () => $"expected {expected}, was {state}");
    }

    private static Task WaitForAsync(
        WebApplicationFactory<Program> api, Func<OperationsContext, Task<int>> count, int expected)
    {
        var actual = 0;
        return UntilAsync(async () =>
        {
            await using var database = OpenDatabase(api);
            return (actual = await count(database)) == expected;
        }, () => $"expected {expected} rows, found {actual}");
    }

    private static OperationsContext OpenDatabase(WebApplicationFactory<Program> api) =>
        api.Services.GetRequiredService<IDbContextFactory<OperationsContext>>().CreateDbContext();

    /// <summary>Shorter than the telemetry timeout, after which every robot is offline.</summary>
    private static async Task UntilAsync(Func<Task<bool>> condition, Func<string> failure, int seconds = 8)
    {
        var elapsed = Stopwatch.StartNew();
        while (!await condition())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(seconds))
                Assert.Fail(failure());
            await Task.Delay(50, Cancellation);
        }
    }
}
