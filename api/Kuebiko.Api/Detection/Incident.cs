using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Kuebiko.Api.Detection;

public enum Cause
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("battery_depleted")] BatteryDepleted,
    [JsonStringEnumMemberName("configuration")] Configuration,
    [JsonStringEnumMemberName("obstacle")] Obstacle,
}

/// <param name="Cause">The candidate this supports.</param>
/// <param name="At">When it was measured, by the clock of the robot.</param>
/// <param name="MessageId">The message it came from.</param>
public sealed record Evidence(Cause Cause, string Description, string Value, DateTimeOffset At, Guid MessageId);

/// <summary>A robot that stopped. Its id is that of the message that opened it.</summary>
public sealed record Incident(Guid Id, Guid? MissionId, DateTimeOffset StoppedAt, DateTimeOffset OpenedAt)
{
    /// <summary>The mission started while nobody was listening and may never have moved: it stopped at <see cref="StoppedAt"/> or before.</summary>
    public bool StoppedEarlier { get; init; }

    public DateTimeOffset? ResolvedAt { get; init; }
    public ImmutableArray<Evidence> Evidence { get; init; } = [];
    public int RuleVersion { get; init; }

    /// <summary>Where the odometer was when the robot stopped or the current mission started.</summary>
    public double? ResumeOdometer { get; init; }

    /// <summary>More than one candidate is as inconclusive as none: a wrong cause is worse than an unknown one.</summary>
    [JsonIgnore]
    public Cause Cause => Evidence.Select(evidence => evidence.Cause).Distinct().ToList() is [var only] ? only : Cause.Unknown;

    [JsonIgnore]
    public TimeSpan? Downtime => ResolvedAt - StoppedAt;
}
