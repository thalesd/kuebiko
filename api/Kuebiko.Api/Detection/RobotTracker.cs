using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Detection;

/// <summary>Pure functions: how each message changes a robot, and which state it is in at a given moment.</summary>
public static class RobotTracker
{
    public static RobotState StateAt(RobotSnapshot robot, DateTimeOffset now, DetectionOptions options)
    {
        if (!robot.Connected || robot.LastSeenAt is not { } seen || now - seen >= options.TelemetryTimeout)
            return RobotState.Offline;
        if (IsStopped(robot, options))
            return RobotState.Stopped;
        return robot.ActiveMissionId is null ? RobotState.Idle : RobotState.Navigating;
    }

    /// <summary>Null when it is not offline.</summary>
    public static OfflineReason? OfflineReasonAt(RobotSnapshot robot, DateTimeOffset now, DetectionOptions options) =>
        StateAt(robot, now, options) != RobotState.Offline ? null
        : robot.Connected ? OfflineReason.Silent
        : robot.TurnedOff ? OfflineReason.TurnedOff
        : OfflineReason.ConnectionLost;

    /// <summary>Whether it stopped in the middle of a mission, even if the connection was lost since.</summary>
    public static bool IsStopped(RobotSnapshot robot, DetectionOptions options) =>
        robot.Halted || (robot.ActiveMissionId is not null && !IsMoving(robot, options));

    public static (RobotSnapshot Robot, ImmutableArray<MissionChange> Changes) Apply(
        RobotSnapshot robot, RobotMessage message, DateTimeOffset receivedAt, DetectionOptions options) =>
        message switch
        {
            StatusMessage status => (robot with
            {
                Connected = status.Online,
                TurnedOff = status.TurnedOff,
                LastSeenAt = status.Online ? receivedAt : robot.LastSeenAt,
            }, []),
            TelemetryMessage telemetry => ApplyTelemetry(robot, telemetry, receivedAt, options),
            EventMessage { Type: RobotEventType.MissionStarted } started =>
                Start(robot, started.MissionId, started.Timestamp, started.Late),
            EventMessage ended => End(robot, ended),
            ConfigMessage config => (ApplyConfig(robot, config), []),
            _ => (robot, []),
        };

    public static ImmutableArray<OdometerSample> AddSample(
        ImmutableArray<OdometerSample> samples, OdometerSample sample, TimeSpan window)
    {
        // The odometer goes back to zero when the bridge restarts. A clock set back also makes old samples useless.
        if (samples.Length > 0 && (sample.Meters < samples[^1].Meters || sample.At < samples[^1].At))
            return [sample];
        samples = samples.Add(sample);
        var first = 0;
        while (first + 1 < samples.Length && samples[first + 1].At <= sample.At - window)
            first++;
        return samples[first..];
    }

    private static bool IsMoving(RobotSnapshot robot, DetectionOptions options)
    {
        if (robot.Samples.IsEmpty)
            return true;
        var last = robot.Samples[^1];
        var windowStart = last.At - options.StoppedWindow;
        if (robot.MissionStartedAt > windowStart || robot.Samples[0].At > windowStart)
            return true; // Not observed for long enough to say otherwise.
        // The contract has millimeters; rounding removes the noise of the subtraction.
        return Math.Round(last.Meters - robot.Samples[0].Meters, 3) >= options.StoppedDistanceMeters;
    }

    private static (RobotSnapshot, ImmutableArray<MissionChange>) ApplyTelemetry(
        RobotSnapshot robot, TelemetryMessage message, DateTimeOffset receivedAt, DetectionOptions options)
    {
        var advanced = message.Telemetry.Odometer > robot.Telemetry?.Odometer;
        robot = robot with
        {
            LastSeenAt = receivedAt,
            LastTelemetry = message,
            LastAdvanceAt = advanced ? message.Timestamp : robot.LastAdvanceAt,
            LastAdvanceEarlier = advanced
                ? message.Timestamp - robot.LastTelemetry!.Timestamp > options.ObservationGap : robot.LastAdvanceEarlier,
            Samples = AddSample(robot.Samples, new(message.Timestamp, message.Telemetry.Odometer), options.StoppedWindow),
        };
        var reported = message.Telemetry.MissionId;
        if (reported == robot.ActiveMissionId || message.Timestamp < robot.MissionStartedAt)
            return (robot, []);
        if (reported is { } mission)
            return mission == robot.LastMissionId ? (robot, []) : Start(robot, mission, message.Timestamp);
        // A cancellation has no event of its own. An abort may still arrive later and correct this.
        var canceled = new MissionChange(robot.ActiveMissionId!.Value, MissionStatus.Canceled, message.Timestamp);
        return (WithoutMission(robot, halted: false), [canceled]);
    }

    private static RobotSnapshot ApplyConfig(RobotSnapshot robot, ConfigMessage message)
    {
        var config = JsonNode.Parse(message.ValuesJson)!.AsObject().ToImmutableSortedDictionary(
            property => property.Key,
            property => property.Value!.ToJsonString() is var value
                && robot.Config.TryGetValue(property.Key, out var known) && known.Value == value
                    ? known : new Setting(property.Value!.ToJsonString(), message.Timestamp, message.Id));
        robot = robot with { Config = config };
        return robot.ReferenceConfig.IsEmpty ? robot with { ReferenceConfig = Values(config) } : robot;
    }

    private static ImmutableSortedDictionary<string, string> Values(ImmutableSortedDictionary<string, Setting> config) =>
        config.ToImmutableSortedDictionary(setting => setting.Key, setting => setting.Value.Value);

    private static (RobotSnapshot, ImmutableArray<MissionChange>) Start(
        RobotSnapshot robot, Guid mission, DateTimeOffset at, bool late = false)
    {
        ImmutableArray<MissionChange> changes = [new(mission, MissionStatus.Active, at)];
        if (mission == robot.LastMissionId)
            return (robot, changes);
        if (robot.ActiveMissionId is { } replaced && replaced != mission)
        {
            robot = WithoutMission(robot, halted: false);
            changes = changes.Insert(0, new(replaced, MissionStatus.Canceled, at));
        }
        return (robot with
        {
            ActiveMissionId = mission, MissionStartedAt = at, MissionStartedEarlier = late, Halted = false,
        }, changes);
    }

    private static (RobotSnapshot, ImmutableArray<MissionChange>) End(RobotSnapshot robot, EventMessage message)
    {
        var status = message.Type switch
        {
            RobotEventType.MissionSucceeded => MissionStatus.Succeeded,
            RobotEventType.MissionAborted => MissionStatus.Aborted,
            RobotEventType.BatteryDepleted => MissionStatus.BatteryDepleted,
            _ => throw new InvalidOperationException(message.Type.ToString()),
        };
        // A mission already replaced by another says nothing about the robot now.
        var current = robot.ActiveMissionId ?? robot.LastMissionId ?? message.MissionId;
        if (current == message.MissionId)
        {
            robot = WithoutMission(robot with { ActiveMissionId = current }, halted: status != MissionStatus.Succeeded);
            if (status == MissionStatus.Succeeded && !robot.Config.IsEmpty)
                robot = robot with { ReferenceConfig = Values(robot.Config), ReferenceMissionId = current };
        }
        return (robot, [new(message.MissionId, status, message.Timestamp, message.Reason)]);
    }

    private static RobotSnapshot WithoutMission(RobotSnapshot robot, bool halted) => robot with
    {
        LastMissionId = robot.ActiveMissionId,
        ActiveMissionId = null,
        Halted = halted,
    };
}
