using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
        var transitions = records.FindAll(record => record.Channel == "events");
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

        var telemetry = records.FindAll(record => record.Channel == "telemetry");
        await WaitForAsync(api, database => database.Telemetry.CountAsync(row => row.RobotId == _robotId), telemetry.Count);
        await using var database = OpenDatabase(api);
        var missions = await database.Missions.Where(row => row.RobotId == _robotId).ToListAsync(Cancellation);
        Assert.Equal(2, missions.Count);
        Assert.All(missions, mission =>
        {
            Assert.Equal(MissionStatus.Succeeded, mission.Status);
            Assert.True(mission.EndedAt > mission.StartedAt);
        });
        Assert.Equal(4, await database.RobotEvents.CountAsync(row => row.RobotId == _robotId, Cancellation));

        var robot = await api.CreateClient().GetFromJsonAsync<RobotDetail>($"/api/robots/{_robotId}", Json, Cancellation);
        var last = telemetry[^1].Message["payload"]!;
        Assert.Equal((double)last["odometer"]!, robot!.Odometer);
        Assert.Equal((double)last["batteryPercent"]!, robot.BatteryPercent);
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
        int Unique(string channel) => records.Where(record => record.Channel == channel)
            .DistinctBy(record => (string)record.Message["messageId"]!).Count();
        Assert.Equal(Unique("telemetry"), await database.Telemetry.CountAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(Unique("events"), await database.RobotEvents.CountAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(Unique("config"), await database.ConfigSnapshots.CountAsync(row => row.RobotId == _robotId, Cancellation));
        Assert.Equal(
            [MissionStatus.Succeeded, MissionStatus.BatteryDepleted, MissionStatus.Succeeded],
            await database.Missions.Where(row => row.RobotId == _robotId).OrderBy(row => row.StartedAt)
                .Select(row => row.Status).ToListAsync(Cancellation));
    }

    [Fact]
    public async Task Restart_keeps_the_state_and_receives_the_events_of_the_meantime()
    {
        var records = Fixture.LoadAs("obstacle", _robotId);
        var aborted = records.FindIndex(record => record.Type == "mission_aborted");
        var restarted = records.FindIndex(aborted, record => record.Type == "mission_started");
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
        await PublishAsync([records[restarted]]); // Nobody is listening now.
        await using (var api = await StartApiAsync())
            await WaitForStateAsync(api, RobotState.Navigating);
    }

    [Fact]
    public async Task Invalid_message_does_not_block_the_next_ones()
    {
        await using var api = await StartApiAsync();
        await _robot.PublishStringAsync($"robots/{_robotId}/events", "not json", MqttQualityOfServiceLevel.AtLeastOnce,
            cancellationToken: Cancellation);
        // Valid for the contract, but PostgreSQL does not store this character.
        var records = Fixture.LoadAs("obstacle", _robotId);
        var aborted = records.First(record => record.Type == "mission_aborted");
        aborted.Message["payload"]!["reason"] = "\0";
        await PublishAsync([aborted]);
        await PublishAsync(records[..3]);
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
        foreach (var record in records)
            robot = RobotTracker.Apply(robot, Contract.MessageParser.Parse(record.Topic, record.Body),
                DateTimeOffset.UnixEpoch, options).Robot;
        return [.. robot.Samples];
    }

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
                .WithQualityOfServiceLevel(record.Channel == "telemetry"
                    ? MqttQualityOfServiceLevel.AtMostOnce : MqttQualityOfServiceLevel.AtLeastOnce)
                .WithRetainFlag(record.Channel is "status" or "config")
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
    private static async Task UntilAsync(Func<Task<bool>> condition, Func<string> failure)
    {
        var elapsed = Stopwatch.StartNew();
        while (!await condition())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(8))
                Assert.Fail(failure());
            await Task.Delay(50, Cancellation);
        }
    }
}
