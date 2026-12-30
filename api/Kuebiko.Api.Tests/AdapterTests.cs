using System.Collections.Immutable;
using System.Text;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Tests;

/// <summary>The examples are those of the document that defined contract v2.</summary>
public class AdapterTests
{
    private const string Mission = "0b9f7c1e-5a0e-4a53-9a55-1f6f4a1d2c01", Other = "6ec29a10-ec88-43d0-a621-2ac3024a481c";
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 11, 0, 0, TimeSpan.Zero);

    private const string Running = """
        "lastNodeId": "start", "lastNodeSequenceId": 0,
        "nodeStates": [{ "nodeId": "goal", "sequenceId": 2, "released": true,
                         "nodePosition": { "x": 2.0, "y": 0.5, "mapId": "tb3_sandbox" } }],
        "edgeStates": [{ "edgeId": "start-goal", "sequenceId": 1, "released": true }], "errors": []
        """;
    private const string Succeeded = """
        "lastNodeId": "goal", "lastNodeSequenceId": 2, "nodeStates": [], "edgeStates": [], "errors": []
        """;
    private const string Canceled = """
        "lastNodeId": "start", "lastNodeSequenceId": 0, "nodeStates": [], "edgeStates": [], "errors": []
        """;
    private static readonly string Aborted = Failed("NODE_UNREACHABLE", "CRITICAL", "Nav2 aborted the goal");
    private static readonly string Depleted = Failed("BATTERY_DEPLETED", "FATAL", "The battery ran out");

    private static string Failed(string type, string level, string description) => $$"""
        "lastNodeId": "start", "lastNodeSequenceId": 0,
        "nodeStates": [{ "nodeId": "goal", "sequenceId": 2, "released": true }],
        "edgeStates": [{ "edgeId": "start-goal", "sequenceId": 1, "released": true }],
        "errors": [{ "errorType": "{{type}}", "errorLevel": "{{level}}", "errorDescription": "{{description}}",
                     "errorReferences": [{ "referenceKey": "nodeId", "referenceValue": "goal" }] }]
        """;

    private readonly Dictionary<string, long> _next = [];
    private AdapterState _state = new();

    private Translation Send(double second, string topic, string body, long? headerId = null)
    {
        var channel = topic[(topic.LastIndexOf('/') + 1)..];
        var number = headerId ?? _next.GetValueOrDefault(channel);
        _next[channel] = number + 1;
        var json = $$"""
            { "headerId": {{number}}, "timestamp": "{{Start.AddSeconds(second):yyyy-MM-ddTHH:mm:ss.fffZ}}",
              "version": "{{(channel switch { "sensors" => "1.1.0", "config" => "1.0.0", _ => "3.0.1" })}}",
              "manufacturer": "ROBOTIS", "serialNumber": "tb3-01", {{body}} }
            """;
        var translation = Adapter.Translate(_state, MessageParser.Parse(topic, Encoding.UTF8.GetBytes(json)));
        _state = AdapterState.FromJson(translation.State.ToJson()); // As after a restart of the API.
        return translation;
    }

    private Translation State(double second, string order, string mission = Mission, double battery = 76.5, long? headerId = null) =>
        Send(second, "vda5050/v3/ROBOTIS/tb3-01/state", $$"""
            "orderId": "{{mission}}", "orderUpdateId": 0, {{order}},
            "mobileRobotPosition": { "x": 1.2, "y": -0.45, "theta": 0.31, "mapId": "tb3_sandbox", "localized": true },
            "velocity": { "vx": 0.18, "vy": 0.0, "omega": 0.05 }, "driving": true, "actionStates": [],
            "instantActionStates": [], "powerSupply": { "stateOfCharge": {{FormattableString.Invariant($"{battery}")}}, "charging": false },
            "operatingMode": "AUTOMATIC", "safetyState": { "activeEmergencyStop": "NONE", "fieldViolation": false }
            """, headerId);

    private Translation Sensors(double second, string ratio = "0.12", string lastMovedAt = "\"2026-12-30T10:59:58.250Z\"") =>
        Send(second, "kuebiko/v1/ROBOTIS/tb3-01/sensors", $$"""
            "odometer": 14.35, "lastMovedAt": {{lastMovedAt}}, "laser": { "totalBeams": 360, "validBeams": 342, "tooCloseBeams": 0, "nearObstacleRatio": {{ratio}} }
            """);

    private Translation Visualization(double second) =>
        Send(second, "vda5050/v3/ROBOTIS/tb3-01/visualization", $$"""
            "referenceStateHeaderId": {{_next.GetValueOrDefault("state") - 1}},
            "mobileRobotPosition": { "x": 1.22, "y": -0.44, "theta": 0.31, "mapId": "tb3_sandbox", "localized": true },
            "velocity": { "vx": 0.18, "vy": 0.0, "omega": 0.05 }
            """);

    private Translation Connection(double second, string state, long? headerId = null) =>
        Send(second, "vda5050/v3/ROBOTIS/tb3-01/connection", $"\"connectionState\": \"{state}\"", headerId);

    private ImmutableArray<RobotMessage> Second(double second)
    {
        Assert.Empty(Sensors(second).Messages);
        return Visualization(second).Messages;
    }

    private static (RobotEventType, string)[] Events(IEnumerable<RobotMessage> messages) =>
        [.. messages.OfType<EventMessage>().Select(message => (message.Type, message.MissionId.ToString()))];

    private void Follow()
    {
        State(0, Canceled, mission: "");
        Assert.Single(Second(0.5));
    }

    [Fact]
    public void Telemetry_joins_the_three_messages()
    {
        State(0, Running);
        var sensors = Sensors(1);
        var visualization = Visualization(1);
        var telemetry = Assert.IsType<TelemetryMessage>(visualization.Messages[0]);
        Assert.Equal(new Telemetry(new Pose(1.22, -0.44, 0.31), 14.35, Start.AddSeconds(-1.75), 0.18, 76.5, 0.12, Guid.Parse(Mission)),
            telemetry.Telemetry);
        Assert.Equal((sensors.Id, Start.AddSeconds(1)), (telemetry.Id, telemetry.Timestamp));
        Assert.Equal(Start, telemetry.BatterySource!.At);
    }

    [Fact]
    public void A_robot_may_not_know_when_it_last_moved()
    {
        State(0, Running);
        Sensors(1, lastMovedAt: "null");
        Assert.Null(((TelemetryMessage)Visualization(1).Messages[0]).Telemetry.LastMovedAt);
        Assert.Throws<ContractException>(() => Sensors(2, lastMovedAt: "\"2026-02-31T10:00:00.000Z\""));
    }

    [Fact]
    public void Halves_of_different_moments_are_not_joined()
    {
        Follow();
        Sensors(1);
        Assert.Empty(Visualization(2).Messages);
        Assert.Single(Sensors(2).Messages);
    }

    [Fact]
    public void Nothing_is_said_of_a_robot_whose_last_state_was_lost()
    {
        Follow();
        _next["state"]++;
        Assert.Empty(Second(1));
        State(2, Canceled, mission: "");
        Assert.Single(Second(2.5));
    }

    [Fact]
    public void A_laser_without_readings_is_not_a_free_way()
    {
        State(0, Running);
        Sensors(1, ratio: "null");
        Assert.Null(((TelemetryMessage)Visualization(1).Messages[0]).Telemetry.NearObstacleRatio);
    }

    [Theory]
    [InlineData("succeeded", RobotEventType.MissionSucceeded)]
    [InlineData("aborted", RobotEventType.MissionAborted)]
    [InlineData("depleted", RobotEventType.BatteryDepleted)]
    public void Each_end_is_told_once_and_the_mission_leaves_the_telemetry(string end, RobotEventType expected)
    {
        Follow();
        Assert.Equal([(RobotEventType.MissionStarted, Mission)], Events(State(1, Running).Messages));
        Assert.Empty(State(2, Running).Messages);
        var order = end switch { "succeeded" => Succeeded, "aborted" => Aborted, _ => Depleted };
        var told = State(3, order);
        Assert.Equal([(expected, Mission)], Events(told.Messages));
        Assert.Equal(told.Id, told.Messages[0].Id);
        Assert.Empty(State(3.2, order).Messages);
        Assert.Null(((TelemetryMessage)Second(4)[0]).Telemetry.MissionId);
        Assert.Equal([(RobotEventType.MissionStarted, Other)], Events(State(5, Running, Other).Messages));
    }

    [Fact]
    public void Abort_keeps_its_reason()
    {
        Follow();
        State(1, Running);
        Assert.Equal("Nav2 aborted the goal", ((EventMessage)State(2, Aborted).Messages[0]).Reason);
    }

    [Fact]
    public void Cancellation_only_leaves_the_telemetry()
    {
        Follow();
        State(1, Running);
        Assert.Empty(State(2, Canceled).Messages);
        Assert.Null(((TelemetryMessage)Second(2.5)[0]).Telemetry.MissionId);
    }

    [Fact]
    public void An_abort_of_the_meantime_waits_for_a_telemetry_and_admits_that_it_is_late()
    {
        Follow();
        _next["state"] = 9;
        Assert.Empty(State(60, Aborted).Messages);
        var messages = Second(61);
        Assert.IsType<TelemetryMessage>(messages[0]);
        Assert.Equal([(RobotEventType.MissionStarted, Mission), (RobotEventType.MissionAborted, Mission)], Events(messages));
        Assert.True(((EventMessage)messages[1]).Late);
        Assert.Contains("reported late", ((EventMessage)messages[2]).Reason);
        Assert.Single(Second(62));
    }

    [Fact]
    public void A_waiting_event_waits_through_the_state_of_a_robot_that_brakes()
    {
        Follow();
        State(60, Depleted);
        Assert.Empty(State(60.4, Depleted).Messages);
        var messages = Second(61);
        Assert.IsType<TelemetryMessage>(messages[0]);
        Assert.Equal([(RobotEventType.MissionStarted, Mission), (RobotEventType.BatteryDepleted, Mission)], Events(messages));
    }

    [Fact]
    public void A_waiting_event_is_not_kept_for_ever()
    {
        Follow();
        State(60, Aborted);
        Assert.Equal(2, Events(State(65, Aborted).Messages).Length);
    }

    [Fact]
    public void Connection_tells_turning_off_from_falling()
    {
        StatusMessage Sent(double second, string state) => (StatusMessage)Connection(second, state).Messages[0];
        Assert.Equal((true, false), (Sent(0, "ONLINE").Online, Sent(1, "ONLINE").TurnedOff));
        var off = Sent(2, "OFFLINE");
        var broken = Sent(3, "CONNECTION_BROKEN");
        Assert.Equal((false, true, false, false), (off.Online, off.TurnedOff, broken.Online, broken.TurnedOff));
    }

    [Fact]
    public void Gap_in_the_numbers_is_counted()
    {
        Assert.Equal(0, State(0, Running, headerId: 100).Lost); // Before the first there is nothing to miss.
        Assert.Equal(0, State(1, Running, headerId: 101).Lost);
        Assert.Equal(3, State(2, Running, headerId: 105).Lost);
        Assert.Equal(0, Sensors(2).Lost);
    }

    [Fact]
    public void Same_number_and_time_is_a_repetition_even_out_of_order()
    {
        State(0, Running, headerId: 0);
        State(1, Succeeded, headerId: 1);
        Assert.Equal((true, 0), (State(0, Running, headerId: 0).Repeated, State(1, Succeeded, headerId: 1).Lost));
        Assert.False(State(2, Succeeded, headerId: 2).Repeated);
    }

    [Fact]
    public void Restarted_bridge_loses_nothing()
    {
        Connection(0, "ONLINE");
        State(1, Running, headerId: 120);
        var restarted = State(9, Running, headerId: 0);
        Assert.Equal((false, 0), (restarted.Repeated, restarted.Lost));
        // The Last Will was written when the connection began, and takes the number after ONLINE.
        var will = Connection(0, "CONNECTION_BROKEN", headerId: 1);
        Assert.Equal((false, 0), (will.Repeated, will.Lost));
        var back = Connection(9, "ONLINE", headerId: 0);
        Assert.Equal((false, 0), (back.Repeated, back.Lost));
    }

    [Theory]
    [MemberData(nameof(Recordings))]
    public void Recordings_have_no_gap(string name) =>
        Assert.All(Fixture.Load(name).Translate(), item => Assert.Equal(0, item.Translation.Lost));

    public static TheoryData<string> Recordings => [.. Fixture.Names];

    [Fact]
    public void Order_that_is_not_a_uuid_is_refused() =>
        Assert.Throws<ContractException>(() => State(0, Running, mission: "order-1"));
}
