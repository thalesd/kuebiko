using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kuebiko.Api.Contract;

/// <summary>The last message of a topic.</summary>
public sealed record Position(long HeaderId, DateTimeOffset Timestamp);

public enum OrderPhase { Active, Succeeded, Canceled, Aborted, BatteryDepleted }

public sealed record OrderProgress(Guid Id, OrderPhase Phase);

public sealed record SensorSummary(
    Guid Id, DateTimeOffset At, double Odometer, DateTimeOffset? LastMovedAt, double? NearObstacleRatio);

public sealed record Movement(DateTimeOffset At, long StateHeaderId, Pose Pose, double LinearSpeed);

/// <summary>What the adapter remembers of a robot from one message to the next.</summary>
public sealed record AdapterState
{
    public ImmutableDictionary<string, Position> Last { get; init; } = ImmutableDictionary<string, Position>.Empty;
    public OrderProgress? Order { get; init; }
    public double? BatteryPercent { get; init; }
    public Source? BatterySource { get; init; }

    /// <summary>Halves of the next telemetry. Both have the same time.</summary>
    public SensorSummary? Sensors { get; init; }
    public Movement? Movement { get; init; }

    public DateTimeOffset? LastTelemetryAt { get; init; }

    /// <summary>Events that wait for a telemetry, because the diagnosis needs to know how the robot is now.</summary>
    public ImmutableArray<EventMessage> Waiting { get; init; } = [];

    public string ToJson() => JsonSerializer.Serialize(this);

    public static AdapterState FromJson(string? json) =>
        json is null ? new() : JsonSerializer.Deserialize<AdapterState>(json)!;
}

/// <param name="Id">Identifies the MQTT message inside Kuebiko.</param>
/// <param name="Lost">How many messages of this topic are missing before this one.</param>
/// <param name="Repeated">It had already been processed, so there is nothing else here.</param>
public sealed record Translation(
    AdapterState State, Guid Id, ImmutableArray<RobotMessage> Messages, long Lost = 0, bool Repeated = false);

/// <summary>
/// Pure function that turns the MQTT contract into the internal messages. Only this class knows VDA 5050.
/// </summary>
public static class Adapter
{
    /// <summary>With no telemetry for this long before an event, what is known of the robot is out of date.</summary>
    private static readonly TimeSpan Outdated = TimeSpan.FromSeconds(3);

    public static Translation Translate(AdapterState state, ContractMessage message)
    {
        var id = IdOf(message);
        var last = state.Last.GetValueOrDefault(message.Channel);
        if (last is not null && message.HeaderId <= last.HeaderId && message.Timestamp <= last.Timestamp)
            return new(state, id, [], Repeated: true);
        // A number that goes back with a newer time is a robot that restarted, and not a loss.
        var lost = last is null ? 0 : Math.Max(0, message.HeaderId - last.HeaderId - 1);
        var next = state with { Last = state.Last.SetItem(message.Channel, new(message.HeaderId, message.Timestamp)) };
        var (after, messages) = message.Channel switch
        {
            "connection" => (next, [Connection(id, message)]),
            "config" => (next, [new ConfigMessage(id, message.RobotId, message.Timestamp,
                (string)message.Body["hash"]!, message.Body["values"]!.ToJsonString())]),
            "state" => ReadState(next, id, message, unobserved: last is null || lost > 0),
            "sensors" => Join(next with { Sensors = ReadSensors(id, message) }, message.RobotId),
            "visualization" => Join(next with { Movement = ReadMovement(message) }, message.RobotId),
            _ => throw new InvalidOperationException(message.Channel),
        };
        return new(after, id, messages, lost);
    }

    /// <summary>The same for the same message, however many times it is delivered.</summary>
    private static Guid IdOf(ContractMessage message, string part = "") => new(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{message.Topic}|{message.HeaderId}|{message.Timestamp:O}|{part}")).AsSpan(0, 16));

    private static StatusMessage Connection(Guid id, ContractMessage message)
    {
        var state = (string)message.Body["connectionState"]!;
        return new(id, message.RobotId, message.Timestamp, state == "ONLINE")
        {
            TurnedOff = state is "OFFLINE" or "HIBERNATING",
        };
    }

    private static (AdapterState, ImmutableArray<RobotMessage>) ReadState(
        AdapterState state, Guid id, ContractMessage message, bool unobserved)
    {
        var (before, order) = (state.Order, ReadOrder(message));
        // The robot sends a state whenever it brakes, so a second one may come before the first telemetry.
        var patient = state.Waiting is [var oldest, ..] && message.Timestamp - oldest.Timestamp <= Outdated;
        var messages = ImmutableArray.CreateBuilder<RobotMessage>();
        if (!patient)
            messages.AddRange(state.Waiting);
        var events = new List<EventMessage>();
        if (order is not null && order.Id != before?.Id)
            events.Add(new(IdOf(message, "started"), message.RobotId, message.Timestamp,
                RobotEventType.MissionStarted, order.Id, null) { Late = unobserved || order.Phase != OrderPhase.Active });
        if (order is not null && order != before && Ending(order.Phase) is { } ending)
            events.Add(new(id, message.RobotId, message.Timestamp, ending, order.Id,
                ending == RobotEventType.MissionAborted
                    ? ReasonOf(message) + (unobserved ? " (reported late: it may have happened before)" : "") : null));

        var wait = !(message.Timestamp - state.LastTelemetryAt <= Outdated); // Also when there was none.
        if (!wait)
            messages.AddRange(events);
        return (state with
        {
            Order = order,
            BatteryPercent = (double)message.Body["powerSupply"]!["stateOfCharge"]!,
            BatterySource = new(id, message.Timestamp),
            Waiting = [.. patient ? state.Waiting : [], .. wait ? events : []],
        }, messages.ToImmutable());
    }

    private static OrderProgress? ReadOrder(ContractMessage message)
    {
        var order = (string)message.Body["orderId"]!;
        if (order.Length == 0)
            return null;
        if (!Guid.TryParse(order, out var id))
            throw new ContractException($"{message.Topic}: orderId {order} is not a UUID");
        var errors = message.Body["errors"]!.AsArray().Select(error => (string)error!["errorType"]!).ToHashSet();
        return new(id,
            errors.Contains("BATTERY_DEPLETED") ? OrderPhase.BatteryDepleted
            : errors.Contains("NODE_UNREACHABLE") ? OrderPhase.Aborted
            : message.Body["nodeStates"]!.AsArray().Count > 0 ? OrderPhase.Active
            : (string)message.Body["lastNodeId"]! == "goal" ? OrderPhase.Succeeded
            : OrderPhase.Canceled);
    }

    private static string? ReasonOf(ContractMessage message) => (string?)message.Body["errors"]!.AsArray()
        .First(error => (string)error!["errorType"]! == "NODE_UNREACHABLE")!["errorDescription"];

    /// <summary>A cancellation has no event: the telemetry without a mission tells it.</summary>
    private static RobotEventType? Ending(OrderPhase phase) => phase switch
    {
        OrderPhase.Succeeded => RobotEventType.MissionSucceeded,
        OrderPhase.Aborted => RobotEventType.MissionAborted,
        OrderPhase.BatteryDepleted => RobotEventType.BatteryDepleted,
        _ => null,
    };

    private static SensorSummary ReadSensors(Guid id, ContractMessage message) => new(id, message.Timestamp,
        (double)message.Body["odometer"]!, ReadLastMovedAt(message), (double?)message.Body["laser"]!["nearObstacleRatio"]);

    private static DateTimeOffset? ReadLastMovedAt(ContractMessage message)
    {
        if ((string?)message.Body["lastMovedAt"] is not { } time)
            return null;
        // The schema accepts dates that do not exist.
        return DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, out var at) ? at
            : throw new ContractException($"{message.Topic}: lastMovedAt {time} is not a date");
    }

    private static Movement? ReadMovement(ContractMessage message) =>
        // Optional in the standard. Without them there is nothing to follow.
        message.Body["mobileRobotPosition"] is { } position && message.Body["velocity"] is { } velocity
            ? new(message.Timestamp, (long)message.Body["referenceStateHeaderId"]!,
                new((double)position["x"]!, (double)position["y"]!, (double)position["theta"]!), (double?)velocity["vx"] ?? 0)
            : null;

    /// <summary>
    /// Makes one telemetry of the two messages with the same time and of the state that they refer to. If that state
    /// was lost, the mission may have ended without the API knowing: it waits for the next one, at most 5 s away.
    /// </summary>
    private static (AdapterState, ImmutableArray<RobotMessage>) Join(AdapterState state, string robotId)
    {
        if (state is not { Sensors: { } sensors, Movement: { } movement, BatteryPercent: { } battery }
            || sensors.At != movement.At || state.Last["state"].HeaderId != movement.StateHeaderId)
            return (state, []);
        var mission = state.Order is { Phase: OrderPhase.Active } order ? order.Id : (Guid?)null;
        var telemetry = new TelemetryMessage(sensors.Id, robotId, sensors.At, new(
            movement.Pose, sensors.Odometer, sensors.LastMovedAt, movement.LinearSpeed, battery, sensors.NearObstacleRatio, mission))
        {
            BatterySource = state.BatterySource,
        };
        return (state with { Sensors = null, Movement = null, LastTelemetryAt = sensors.At, Waiting = [] },
            [telemetry, .. state.Waiting]);
    }
}
