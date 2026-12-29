namespace Kuebiko.Api.Contract;

public abstract record RobotMessage(Guid Id, string RobotId, DateTimeOffset Timestamp);

public sealed record TelemetryMessage(Guid Id, string RobotId, DateTimeOffset Timestamp, Telemetry Telemetry)
    : RobotMessage(Id, RobotId, Timestamp);

public sealed record EventMessage(
    Guid Id, string RobotId, DateTimeOffset Timestamp, RobotEventType Type, Guid MissionId, string? Reason)
    : RobotMessage(Id, RobotId, Timestamp);

public sealed record ConfigMessage(Guid Id, string RobotId, DateTimeOffset Timestamp, string Hash, string ValuesJson)
    : RobotMessage(Id, RobotId, Timestamp);

public sealed record StatusMessage(Guid Id, string RobotId, DateTimeOffset Timestamp, bool Online)
    : RobotMessage(Id, RobotId, Timestamp);

public sealed record Telemetry(
    Pose Pose, double Odometer, double LinearSpeed, double BatteryPercent, double NearObstacleRatio, Guid? MissionId);

public sealed record Pose(double X, double Y, double Yaw);

public enum RobotEventType { MissionStarted, MissionSucceeded, MissionAborted, BatteryDepleted }
