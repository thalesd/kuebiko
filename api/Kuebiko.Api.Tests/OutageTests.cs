using Kuebiko.Api.Contract;
using Kuebiko.Api.Detection;

namespace Kuebiko.Api.Tests;

/// <summary>What is known, and what is not, of a robot that was not being listened to.</summary>
public class OutageTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 10, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    private readonly DetectionOptions _options = new();
    private RobotSnapshot _robot = new("tb3-01");
    private Incident? _incident;

    private static DateTimeOffset At(double second) => Start.AddSeconds(second);

    private void Apply(RobotMessage message)
    {
        var outcome = RobotMonitor.Process(_robot, message, message.Timestamp, _options);
        (_robot, _incident) = (outcome.Robot, outcome.Incident ?? _incident);
    }

    private void Telemetry(double second, double odometer, Guid? mission, double? moved = null) =>
        Apply(new TelemetryMessage(Guid.NewGuid(), "tb3-01", At(second),
            new(new(0, 0, 0), odometer, moved is { } at ? At(at) : null, 0, 90, null, mission)));

    private void Event(double second, RobotEventType type, Guid mission, bool late = false) =>
        Apply(new EventMessage(Guid.NewGuid(), "tb3-01", At(second), type, mission, null) { Late = late });

    [Fact]
    public void Stop_that_was_watched_has_an_exact_time()
    {
        Event(0, RobotEventType.MissionStarted, A);
        Telemetry(1, 0, A);
        Telemetry(2, 1, A, moved: 1.9);
        Telemetry(3, 1, A, moved: 1.9);
        Event(4, RobotEventType.MissionAborted, A);
        Assert.Equal((At(1.9), false), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Stop_during_the_silence_has_the_time_that_the_robot_gives()
    {
        Event(0, RobotEventType.MissionStarted, A);
        Telemetry(1, 0, A);
        Telemetry(31, 1, A, moved: 7.5);
        Event(32, RobotEventType.MissionAborted, A);
        Assert.Equal((At(7.5), false), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Robot_that_did_not_move_during_the_silence_had_already_stopped()
    {
        Event(0, RobotEventType.MissionStarted, A);
        Telemetry(1, 0, A);
        Telemetry(2, 1, A, moved: 1.9);
        Telemetry(31, 1, null, moved: 1.9);
        Event(32, RobotEventType.MissionAborted, A);
        Assert.Equal((At(1.9), false), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Bridge_that_restarted_does_not_erase_the_last_movement()
    {
        Event(0, RobotEventType.MissionStarted, A);
        Telemetry(1, 0, A);
        Telemetry(2, 1, A, moved: 1.9);
        Telemetry(9, 0, A);
        Event(10, RobotEventType.MissionAborted, A);
        Assert.Equal((At(1.9), false), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Mission_that_started_and_stopped_unseen_has_the_time_that_the_robot_gives()
    {
        Telemetry(1, 1, null, moved: 0.5);
        Telemetry(31, 3, null, moved: 12.25); // The adapter holds the events until it knows how the robot is now.
        Event(30.5, RobotEventType.MissionStarted, B, late: true);
        Event(30.5, RobotEventType.MissionAborted, B);
        Assert.Equal((At(12.25), false), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Without_knowing_the_robot_before_the_movement_may_be_from_another_mission()
    {
        Telemetry(31, 3, null, moved: 12.25);
        Event(32, RobotEventType.MissionStarted, B, late: true);
        Event(32, RobotEventType.MissionAborted, B);
        Assert.Equal((At(32), true), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Mission_that_started_unseen_and_never_moved_makes_the_time_approximate()
    {
        Telemetry(1, 1, null, moved: 0.5);
        Telemetry(31, 1, null, moved: 0.5);
        Event(32, RobotEventType.MissionStarted, B, late: true);
        Event(32, RobotEventType.MissionAborted, B);
        Assert.Equal((At(32), true), (_incident!.StoppedAt, _incident.StoppedEarlier));
    }

    [Fact]
    public void Laser_without_readings_is_no_evidence_of_an_obstacle()
    {
        Event(0, RobotEventType.MissionStarted, A);
        Telemetry(1, 0, A);
        Event(2, RobotEventType.MissionAborted, A);
        Assert.Equal((Cause.Unknown, 0), (_incident!.Cause, _incident.Evidence.Length));
    }

    [Theory]
    [InlineData(true, false, 1, null)]
    [InlineData(true, false, 11, OfflineReason.Silent)]
    [InlineData(false, true, 1, OfflineReason.TurnedOff)]
    [InlineData(false, false, 1, OfflineReason.ConnectionLost)]
    public void Turned_off_disconnected_and_silent_are_different(bool online, bool turnedOff, double second, OfflineReason? expected)
    {
        Apply(new StatusMessage(Guid.NewGuid(), "tb3-01", At(0), online) { TurnedOff = turnedOff });
        Assert.Equal(expected, RobotTracker.OfflineReasonAt(_robot, At(second), _options));
    }
}
