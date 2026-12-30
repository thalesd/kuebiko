using Kuebiko.Api.Contract;
using Kuebiko.Api.Detection;

namespace Kuebiko.Api.Tests;

public class RobotTrackerTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 10, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    private readonly DetectionOptions _options = new();
    private readonly List<MissionChange> _changes = [];
    private RobotSnapshot _robot = new("tb3-01");

    /// <summary>How far the clock of the API is ahead of the robot's.</summary>
    private TimeSpan _skew = TimeSpan.Zero;

    private static DateTimeOffset At(double second) => Start.AddSeconds(second);

    private void Apply(double second, RobotMessage message)
    {
        var (robot, changes) = RobotTracker.Apply(_robot, message, At(second) + _skew, _options);
        _robot = robot;
        _changes.AddRange(changes);
    }

    private void Status(double second, bool online) =>
        Apply(second, new StatusMessage(Guid.NewGuid(), "tb3-01", At(second), online));

    private void Event(double second, RobotEventType type, Guid mission) =>
        Apply(second, new EventMessage(Guid.NewGuid(), "tb3-01", At(second), type, mission,
            type == RobotEventType.MissionAborted ? "NO_VALID_PATH (208)" : null));

    private void Telemetry(double second, double odometer, Guid? mission) =>
        Apply(second, new TelemetryMessage(Guid.NewGuid(), "tb3-01", At(second),
            new Telemetry(new Pose(0, 0, 0), odometer, odometer > _robot.Telemetry?.Odometer ? At(second) : _robot.LastMovedAt, 0, 90, 0.3, mission)));

    private RobotState StateAt(double second) => RobotTracker.StateAt(_robot, At(second) + _skew, _options);

    // Connection

    [Fact]
    public void Unknown_robot_is_offline() => Assert.Equal(RobotState.Offline, StateAt(0));

    [Fact]
    public void Online_without_mission_is_idle()
    {
        Status(0, true);
        Telemetry(1, 0, null);
        Assert.Equal(RobotState.Idle, StateAt(1));
    }

    [Theory]
    [InlineData(10.999, RobotState.Idle)]
    [InlineData(11, RobotState.Offline)]
    public void Silence_of_ten_seconds_is_offline(double second, RobotState expected)
    {
        Status(0, true);
        Telemetry(1, 0, null);
        Assert.Equal(expected, StateAt(second));
    }

    [Fact]
    public void Events_do_not_replace_telemetry()
    {
        Status(0, true);
        Event(9, RobotEventType.MissionStarted, A);
        Assert.Equal(RobotState.Offline, StateAt(10));
    }

    [Fact]
    public void Last_will_is_offline_at_once_and_online_brings_the_robot_back()
    {
        Status(0, true);
        Telemetry(1, 0, null);
        Status(2, false);
        Assert.Equal(RobotState.Offline, StateAt(2));
        Status(3, true);
        Assert.Equal(RobotState.Idle, StateAt(3));
    }

    // Movement

    [Theory]
    [InlineData(0.099, RobotState.Stopped)]
    [InlineData(0.10, RobotState.Navigating)]
    public void Mission_needs_ten_centimeters_in_fifteen_seconds(double advance, RobotState expected)
    {
        Status(0, true);
        Event(0, RobotEventType.MissionStarted, A);
        for (var second = 0; second < 15; second++)
            Telemetry(second, 1.25, A);
        Assert.Equal(RobotState.Navigating, StateAt(14));
        Telemetry(15, 1.25 + advance, A);
        Assert.Equal(expected, StateAt(15));
    }

    [Fact]
    public void Creeping_is_measured_over_the_window_and_not_since_the_last_advance()
    {
        Status(0, true);
        Event(0, RobotEventType.MissionStarted, A);
        for (var second = 0; second <= 60; second++)
        {
            Telemetry(second, second * 0.006, A); // 0.09 m in 15 s
            Assert.Equal(second < 15 ? RobotState.Navigating : RobotState.Stopped, StateAt(second));
        }
    }

    [Fact]
    public void Waiting_before_the_mission_does_not_count_as_stopped()
    {
        Status(0, true);
        for (var second = 0; second <= 30; second++)
            Telemetry(second, 0, null);
        Event(30.5, RobotEventType.MissionStarted, A);
        for (var second = 31; second <= 45; second++)
            Telemetry(second, 0, A);
        Assert.Equal(RobotState.Navigating, StateAt(45));
        Telemetry(46, 0, A);
        Assert.Equal(RobotState.Stopped, StateAt(46));
    }

    [Fact]
    public void Moving_again_leaves_stopped()
    {
        Status(0, true);
        Event(0, RobotEventType.MissionStarted, A);
        for (var second = 0; second <= 20; second++)
            Telemetry(second, 0, A);
        Assert.Equal(RobotState.Stopped, StateAt(20));
        Telemetry(21, 0.15, A);
        Assert.Equal(RobotState.Navigating, StateAt(21));
    }

    [Fact]
    public void Odometer_reset_restarts_the_window()
    {
        Status(0, true);
        Event(0, RobotEventType.MissionStarted, A);
        for (var second = 0; second <= 20; second++)
            Telemetry(second, 5 + second * 0.2, A);
        for (var second = 21; second <= 35; second++)
            Telemetry(second, 0, A);
        Assert.Equal(RobotState.Navigating, StateAt(35));
        Telemetry(36, 0, A);
        Assert.Equal(RobotState.Stopped, StateAt(36));
    }

    [Theory]
    [InlineData(-3600)]
    [InlineData(3600)]
    public void Clock_difference_does_not_change_the_state(int seconds)
    {
        _skew = TimeSpan.FromSeconds(seconds);
        Status(0, true);
        Event(0, RobotEventType.MissionStarted, A);
        for (var second = 0; second <= 14; second++)
            Telemetry(second, 0, A);
        Assert.Equal(RobotState.Navigating, StateAt(14));
        Telemetry(15, 0, A);
        Assert.Equal(RobotState.Stopped, StateAt(15));
    }

    // Missions

    [Fact]
    public void Success_goes_back_to_idle()
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Assert.Equal(RobotState.Navigating, StateAt(1));
        Event(5, RobotEventType.MissionSucceeded, A);
        Assert.Equal(RobotState.Idle, StateAt(5));
        Assert.Equal([MissionStatus.Active, MissionStatus.Succeeded], _changes.Select(change => change.Status));
    }

    [Theory]
    [InlineData(RobotEventType.MissionAborted, MissionStatus.Aborted)]
    [InlineData(RobotEventType.BatteryDepleted, MissionStatus.BatteryDepleted)]
    public void Failure_stops_the_robot_until_another_mission_starts(RobotEventType failure, MissionStatus status)
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Event(5, failure, A);
        Telemetry(5.5, 1, A); // The bridge may still report the mission while it is being canceled.
        Telemetry(6, 1, null);
        Assert.Equal(RobotState.Stopped, StateAt(6));
        Assert.Equal([MissionStatus.Active, status], _changes.Select(change => change.Status));
        Event(8, RobotEventType.MissionStarted, B);
        Assert.Equal(RobotState.Navigating, StateAt(8));
    }

    [Fact]
    public void Mission_that_vanishes_from_telemetry_was_canceled()
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Telemetry(2, 0, null);
        Assert.Equal(RobotState.Idle, StateAt(2));
        Assert.Equal(new MissionChange(A, MissionStatus.Canceled, At(2)), _changes[^1]);
    }

    [Fact]
    public void Abort_that_arrives_after_telemetry_without_mission_still_stops_the_robot()
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Telemetry(5, 0, null);
        Event(5.1, RobotEventType.MissionAborted, A);
        Assert.Equal(RobotState.Stopped, StateAt(6));
        Assert.Equal(MissionStatus.Aborted, _changes[^1].Status);
    }

    [Fact]
    public void Telemetry_older_than_the_mission_does_not_cancel_it()
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Telemetry(0.9, 0, null);
        Assert.Equal(RobotState.Navigating, StateAt(1));
    }

    [Fact]
    public void Mission_first_seen_in_telemetry_is_active()
    {
        Status(0, true);
        Telemetry(1, 0, A);
        Assert.Equal(RobotState.Navigating, StateAt(1));
        Assert.Equal(new MissionChange(A, MissionStatus.Active, At(1)), Assert.Single(_changes));
    }

    [Fact]
    public void Late_abort_of_a_replaced_mission_does_not_stop_the_robot()
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Event(2, RobotEventType.MissionStarted, B);
        Event(3, RobotEventType.MissionAborted, A);
        Assert.Equal(RobotState.Navigating, StateAt(3));
        Event(4, RobotEventType.MissionSucceeded, B);
        Event(5, RobotEventType.MissionAborted, A);
        Assert.Equal(RobotState.Idle, StateAt(5));
    }

    [Fact]
    public void Offline_hides_stopped_but_does_not_clear_it()
    {
        Status(0, true);
        Event(1, RobotEventType.MissionStarted, A);
        Event(2, RobotEventType.MissionAborted, A);
        Status(3, false);
        Assert.Equal(RobotState.Offline, StateAt(3));
        Status(4, true);
        Assert.Equal(RobotState.Stopped, StateAt(4));
    }
}
