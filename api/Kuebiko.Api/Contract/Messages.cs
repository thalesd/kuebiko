namespace Kuebiko.Api.Contract;

/// <summary>What Kuebiko understands, whatever the MQTT contract. The rules know only these messages.</summary>
public abstract record RobotMessage(Guid Id, string RobotId, DateTimeOffset Timestamp);

/// <summary>The message a value came from.</summary>
public sealed record Source(Guid Id, DateTimeOffset At);

public sealed record TelemetryMessage(Guid Id, string RobotId, DateTimeOffset Timestamp, Telemetry Telemetry)
    : RobotMessage(Id, RobotId, Timestamp)
{
    /// <summary>Null when the battery came in this same message.</summary>
    public Source? BatterySource { get; init; }
}

public sealed record EventMessage(
    Guid Id, string RobotId, DateTimeOffset Timestamp, RobotEventType Type, Guid MissionId, string? Reason)
    : RobotMessage(Id, RobotId, Timestamp)
{
    /// <summary>It may have happened before the timestamp, while nobody was listening to the robot.</summary>
    public bool Late { get; init; }
}

public sealed record ConfigMessage(Guid Id, string RobotId, DateTimeOffset Timestamp, string Hash, string ValuesJson)
    : RobotMessage(Id, RobotId, Timestamp);

public sealed record StatusMessage(Guid Id, string RobotId, DateTimeOffset Timestamp, bool Online)
    : RobotMessage(Id, RobotId, Timestamp)
{
    /// <summary>Offline on purpose, as opposed to a connection that fell.</summary>
    public bool TurnedOff { get; init; }
}

/// <param name="LastMovedAt">When the odometer last went up. Null if it has not since the bridge started.</param>
/// <param name="NearObstacleRatio">Null when the laser measured nothing at all.</param>
public sealed record Telemetry(
    Pose Pose, double Odometer, DateTimeOffset? LastMovedAt, double LinearSpeed, double BatteryPercent, double? NearObstacleRatio,
    Guid? MissionId);

public sealed record Pose(double X, double Y, double Yaw);

public enum RobotEventType { MissionStarted, MissionSucceeded, MissionAborted, BatteryDepleted }
