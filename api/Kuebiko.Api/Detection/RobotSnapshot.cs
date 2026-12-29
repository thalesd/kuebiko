using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Detection;

public enum RobotState { Offline, Idle, Navigating, Stopped }

public enum OfflineReason { TurnedOff, ConnectionLost, Silent }

public enum MissionStatus { Active, Succeeded, Aborted, BatteryDepleted, Canceled }

public sealed class DetectionOptions
{
    public TimeSpan StoppedWindow { get; set; } = TimeSpan.FromSeconds(15);
    public double StoppedDistanceMeters { get; set; } = 0.10;
    public TimeSpan TelemetryTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public double ResumeDistanceMeters { get; set; } = 0.5;
    public double DepletedBatteryPercent { get; set; } = 5;
    public double ObstacleRatio { get; set; } = 0.8;

    /// <summary>Between two telemetries. After a longer silence, when the robot moved is not known exactly.</summary>
    public TimeSpan ObservationGap { get; set; } = TimeSpan.FromSeconds(3);
}

public sealed record OdometerSample(DateTimeOffset At, double Meters);

/// <param name="Value">As written in the JSON message.</param>
/// <param name="MessageId">The message that brought this value, not the last one to repeat it.</param>
public sealed record Setting(string Value, DateTimeOffset At, Guid MessageId);

/// <summary>Everything the rules need to know about a robot. Saved with each message, so a restart changes nothing.</summary>
public sealed record RobotSnapshot(string Id)
{
    /// <summary>Last status announced: false after "offline", which is usually the Last Will.</summary>
    public bool Connected { get; init; }

    /// <summary>It is offline on purpose.</summary>
    public bool TurnedOff { get; init; }

    /// <summary>When the last telemetry or "online" was received, by the clock of the API.</summary>
    public DateTimeOffset? LastSeenAt { get; init; }

    public Guid? ActiveMissionId { get; init; }

    /// <summary>Of the active mission or, without one, of the last.</summary>
    public DateTimeOffset? MissionStartedAt { get; init; }

    /// <summary>The mission was already running when it was first heard of, so it started before that time.</summary>
    public bool MissionStartedEarlier { get; init; }

    public Guid? LastMissionId { get; init; }

    /// <summary>The last mission was aborted or ran out of battery, and no other has started.</summary>
    public bool Halted { get; init; }

    public TelemetryMessage? LastTelemetry { get; init; }

    [JsonIgnore]
    public Telemetry? Telemetry => LastTelemetry?.Telemetry;

    /// <summary>When the odometer last went up, by the clock of the robot.</summary>
    public DateTimeOffset? LastAdvanceAt { get; init; }

    /// <summary>It advanced during a silence, so the last movement may have been before that time.</summary>
    public bool LastAdvanceEarlier { get; init; }

    /// <summary>The stopped window, preceded by the last sample before it. Times are from the robot.</summary>
    public ImmutableArray<OdometerSample> Samples { get; init; } = [];

    public ImmutableSortedDictionary<string, Setting> Config { get; init; } = ImmutableSortedDictionary<string, Setting>.Empty;

    /// <summary>The configuration of the last successful mission or, before any, the first one received.</summary>
    public ImmutableSortedDictionary<string, string> ReferenceConfig { get; init; } = ImmutableSortedDictionary<string, string>.Empty;

    /// <summary>The mission the reference comes from. Null while it is the first configuration received.</summary>
    public Guid? ReferenceMissionId { get; init; }

    public Incident? OpenIncident { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this);

    public static RobotSnapshot FromJson(string json) => JsonSerializer.Deserialize<RobotSnapshot>(json)!;
}

public sealed record MissionChange(Guid MissionId, MissionStatus Status, DateTimeOffset At, string? Reason = null);
