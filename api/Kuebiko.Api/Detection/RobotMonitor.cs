using System.Collections.Immutable;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Detection;

/// <param name="Incident">The incident as it is now, only if this message opened or changed it.</param>
public sealed record Outcome(RobotSnapshot Robot, ImmutableArray<MissionChange> Missions, Incident? Incident);

/// <summary>Pure function: everything one message causes, from the state of the robot to its incident.</summary>
public static class RobotMonitor
{
    public static Outcome Process(
        RobotSnapshot before, RobotMessage message, DateTimeOffset receivedAt, DetectionOptions options)
    {
        var (robot, missions) = RobotTracker.Apply(before, message, receivedAt, options);
        if (robot.OpenIncident is null)
        {
            if (!RobotTracker.IsStopped(robot, options))
                return new(robot, missions, null);
            var opened = Open(robot, message, receivedAt, options);
            return new(robot with { OpenIncident = opened }, missions, opened);
        }

        var incident = FollowOdometer(robot.OpenIncident, before, robot);
        if (HasResumed(robot, incident, message, options))
        {
            var resolved = incident with { ResolvedAt = message.Timestamp };
            return new(robot with { OpenIncident = null }, missions, resolved);
        }
        if (message is EventMessage { Type: RobotEventType.MissionAborted } aborted && aborted.MissionId == incident.MissionId)
        {
            // The battery is judged only when the robot stops. Running out later is not why it stopped.
            var battery = incident.Evidence.Where(evidence => evidence.Cause == Cause.BatteryDepleted);
            incident = incident with
            {
                Evidence = Diagnosis.AtAbort(battery, robot, aborted.Timestamp, options),
                RuleVersion = Diagnosis.RuleVersion,
            };
            return new(robot with { OpenIncident = incident }, missions, incident);
        }
        return new(robot with { OpenIncident = incident }, missions, null);
    }

    private static Incident Open(
        RobotSnapshot robot, RobotMessage message, DateTimeOffset receivedAt, DetectionOptions options)
    {
        // Time spent idle before the mission is not downtime. If the mission started while nobody was listening, a movement
        // since then is taken as its own; without one, only the time when the mission was first heard of is certain.
        var (last, earlier) = robot.LastMovedAt is { } moved
            && (!(moved < robot.MissionStartedAt) || (robot.MissionStartedEarlier && moved > robot.MissionStartedAfter))
                ? (moved, false)
                : (robot.MissionStartedAt ?? message.Timestamp, robot.MissionStartedEarlier);
        var battery = Diagnosis.Battery(robot, message, options);
        return new(message.Id, robot.ActiveMissionId ?? robot.LastMissionId,
            last < message.Timestamp ? last : message.Timestamp, receivedAt)
        {
            StoppedEarlier = earlier,
            Evidence = message is EventMessage { Type: RobotEventType.MissionAborted }
                ? Diagnosis.AtAbort(battery, robot, message.Timestamp, options)
                : [.. battery],
            RuleVersion = Diagnosis.RuleVersion,
            ResumeOdometer = robot.LastTelemetry?.Telemetry.Odometer,
        };
    }

    /// <summary>Measures from the start of a new mission, and again from zero when the odometer is reset.</summary>
    private static Incident FollowOdometer(Incident incident, RobotSnapshot before, RobotSnapshot robot)
    {
        var odometer = robot.LastTelemetry?.Telemetry.Odometer;
        var started = robot.ActiveMissionId is not null && robot.ActiveMissionId != before.ActiveMissionId;
        return started || incident.ResumeOdometer is null || odometer < incident.ResumeOdometer
            ? incident with { ResumeOdometer = odometer }
            : incident;
    }

    private static bool HasResumed(
        RobotSnapshot robot, Incident incident, RobotMessage message, DetectionOptions options) => message switch
    {
        EventMessage { Type: RobotEventType.MissionSucceeded } succeeded =>
            robot.ActiveMissionId is null && robot.LastMissionId == succeeded.MissionId,
        TelemetryMessage { Telemetry: var telemetry } =>
            robot.ActiveMissionId is not null && !RobotTracker.IsStopped(robot, options)
            && Math.Round(telemetry.Odometer - (incident.ResumeOdometer ?? telemetry.Odometer), 3) >= options.ResumeDistanceMeters,
        _ => false,
    };
}
