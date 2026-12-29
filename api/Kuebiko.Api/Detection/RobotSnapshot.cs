using System.Collections.Immutable;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Detection;

public enum RobotState { Offline, Idle, Navigating, Stopped }

public enum MissionStatus { Active, Succeeded, Aborted, BatteryDepleted, Canceled }

public sealed class DetectionOptions
{
    public TimeSpan StoppedWindow { get; set; } = TimeSpan.FromSeconds(15);
    public double StoppedDistanceMeters { get; set; } = 0.10;
    public TimeSpan TelemetryTimeout { get; set; } = TimeSpan.FromSeconds(10);
}

public sealed record OdometerSample(DateTimeOffset At, double Meters);

/// <summary>Everything needed to tell the state of a robot at any moment.</summary>
public sealed record RobotSnapshot(string Id)
{
    /// <summary>Last status announced: false after "offline", which is usually the Last Will.</summary>
    public bool Connected { get; init; }

    /// <summary>When the last telemetry or "online" was received, by the clock of the API.</summary>
    public DateTimeOffset? LastSeenAt { get; init; }

    public Guid? ActiveMissionId { get; init; }
    public DateTimeOffset? MissionStartedAt { get; init; }
    public Guid? LastMissionId { get; init; }

    /// <summary>The last mission was aborted or ran out of battery, and no other has started.</summary>
    public bool Halted { get; init; }

    public Telemetry? Telemetry { get; init; }

    /// <summary>The stopped window, preceded by the last sample before it. Times are from the robot.</summary>
    public ImmutableArray<OdometerSample> Samples { get; init; } = [];
}

public sealed record MissionChange(Guid MissionId, MissionStatus Status, DateTimeOffset At, string? Reason = null);
