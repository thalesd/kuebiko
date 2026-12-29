using System.Collections.Immutable;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Detection;

/// <summary>The rules that look for the cause of a stop. Each returns the evidence for its cause, or nothing.</summary>
public static class Diagnosis
{
    /// <summary>Goes up whenever a rule or a default limit changes, so that results can be compared.</summary>
    public const int RuleVersion = 1;

    /// <param name="message">The message that opened the incident.</param>
    public static IEnumerable<Evidence> Battery(RobotSnapshot robot, RobotMessage message, DetectionOptions options)
    {
        if (message is EventMessage { Type: RobotEventType.BatteryDepleted })
            yield return new(Cause.BatteryDepleted, "The robot reported that its battery ran out", "battery_depleted",
                message.Timestamp, message.Id);
        if (robot.LastTelemetry is { } last && last.Telemetry.BatteryPercent <= options.DepletedBatteryPercent)
            yield return new(Cause.BatteryDepleted, "Battery level when the robot stopped",
                FormattableString.Invariant($"{last.Telemetry.BatteryPercent}%"),
                last.BatterySource?.At ?? last.Timestamp, last.BatterySource?.Id ?? last.Id);
    }

    public static IEnumerable<Evidence> Configuration(RobotSnapshot robot)
    {
        var since = robot.ReferenceMissionId is { } mission
            ? $"the last successful mission ({mission})"
            : "the first configuration received, as no mission has succeeded yet";
        foreach (var (key, setting) in robot.Config)
            if (robot.ReferenceConfig.TryGetValue(key, out var reference) && reference != setting.Value)
                yield return new(Cause.Configuration, $"{key} changed since {since}", $"{reference} -> {setting.Value}",
                    setting.At, setting.MessageId);
    }

    public static IEnumerable<Evidence> Obstacle(RobotSnapshot robot, DateTimeOffset abortedAt, DetectionOptions options)
    {
        if (robot.LastTelemetry is { } last && abortedAt - last.Timestamp < options.TelemetryTimeout
            && last.Telemetry.NearObstacleRatio >= options.ObstacleRatio)
            yield return new(Cause.Obstacle, "Share of laser readings under 1 m in the last telemetry when the abort was reported",
                FormattableString.Invariant($"{last.Telemetry.NearObstacleRatio}"), last.Timestamp, last.Id);
    }

    public static ImmutableArray<Evidence> AtAbort(
        IEnumerable<Evidence> battery, RobotSnapshot robot, DateTimeOffset abortedAt, DetectionOptions options) =>
        [.. battery, .. Configuration(robot), .. Obstacle(robot, abortedAt, options)];
}
