using Kuebiko.Api.Contract;
using Kuebiko.Api.Detection;

namespace Kuebiko.Api.Tests;

public class IncidentTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 10, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();
    private const string Original = """{"planner.tolerance":0.5,"robot_radius":0.22}""";
    private const string Changed = """{"planner.tolerance":0.5,"robot_radius":1.0}""";

    private readonly DetectionOptions _options = new();
    private readonly List<Incident> _history = [];
    private RobotSnapshot _robot = new("tb3-01");

    private static DateTimeOffset At(double second) => Start.AddSeconds(second);

    private Incident Last => _history[^1];

    private Guid Apply(double second, Func<Guid, RobotMessage> create)
    {
        var id = Guid.NewGuid();
        var outcome = RobotMonitor.Process(_robot, create(id), At(second), _options);
        _robot = outcome.Robot;
        if (outcome.Incident is { } incident)
            _history.Add(incident);
        return id;
    }

    private Guid Event(double second, RobotEventType type, Guid mission) =>
        Apply(second, id => new EventMessage(id, "tb3-01", At(second), type, mission,
            type == RobotEventType.MissionAborted ? "NO_VALID_PATH (208)" : null));

    private Guid Started(double second, Guid mission) => Event(second, RobotEventType.MissionStarted, mission);
    private Guid Succeeded(double second, Guid mission) => Event(second, RobotEventType.MissionSucceeded, mission);
    private Guid Aborted(double second, Guid mission) => Event(second, RobotEventType.MissionAborted, mission);
    private Guid Depleted(double second, Guid mission) => Event(second, RobotEventType.BatteryDepleted, mission);

    private Guid Config(double second, string values) =>
        Apply(second, id => new ConfigMessage(id, "tb3-01", At(second), new string('0', 64), values));

    private Guid Telemetry(double second, double odometer, Guid? mission, double near = 0.3, double battery = 90) =>
        Apply(second, id => new TelemetryMessage(id, "tb3-01", At(second),
            new Telemetry(new Pose(0, 0, 0), odometer, odometer > _robot.Telemetry?.Odometer ? At(second) : _robot.LastMovedAt, 0, battery, near, mission)));

    private void Status(double second, bool online) =>
        Apply(second, id => new StatusMessage(id, "tb3-01", At(second), online));

    /// <summary>One successful mission, ten seconds long, that ends with the odometer at 2 m.</summary>
    private void SucceedOnce()
    {
        Status(0, true);
        Config(0, Original);
        Started(1, A);
        for (var second = 2; second <= 10; second++)
            Telemetry(second, 2 * (second - 1) / 9.0, A);
        Succeeded(10.5, A);
        Telemetry(11, 2, null);
    }

    // Opening

    [Fact]
    public void Success_opens_nothing()
    {
        SucceedOnce();
        Assert.Empty(_history);
    }

    [Fact]
    public void Abort_opens_an_incident_since_the_last_advance()
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.5, B);
        Telemetry(14, 2.5, B);
        var abort = Aborted(14.2, B);
        var incident = Assert.Single(_history);
        Assert.Equal((abort, B, At(13), At(14.2)), (incident.Id, incident.MissionId, incident.StoppedAt, incident.OpenedAt));
        Assert.Null(incident.ResolvedAt);
    }

    [Fact]
    public void Lack_of_movement_opens_an_unknown_incident_only_once()
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.5, B);
        for (var second = 14; second <= 40; second++)
            Telemetry(second, 2.5, B);
        var incident = Assert.Single(_history);
        Assert.Equal((At(13), At(28)), (incident.StoppedAt, incident.OpenedAt));
        Assert.Equal(Cause.Unknown, incident.Cause);
        Assert.Empty(incident.Evidence);
    }

    [Fact]
    public void Idle_time_before_the_mission_is_not_downtime()
    {
        SucceedOnce();
        Telemetry(500, 2, null);
        Started(501, B);
        Aborted(503, B);
        Assert.Equal(At(501), Last.StoppedAt);
    }

    [Fact]
    public void Abort_reported_after_the_mission_vanished_from_telemetry_uses_its_start()
    {
        SucceedOnce();
        Started(501, B);
        Telemetry(503, 2, null);
        Aborted(503.1, B);
        Assert.Equal((B, At(501)), (Last.MissionId, Last.StoppedAt));
    }

    [Fact]
    public void Losing_the_connection_opens_nothing_and_closes_nothing()
    {
        SucceedOnce();
        Started(12, B);
        Status(13, false);
        Assert.Empty(_history);
        Status(14, true);
        Aborted(15, B);
        Status(16, false);
        Status(60, true);
        Assert.Single(_history);
        Assert.NotNull(_robot.OpenIncident);
    }

    // Closing

    [Theory]
    [InlineData(0.499, false)]
    [InlineData(0.5, true)]
    public void New_mission_closes_it_after_half_a_meter(double advance, bool closed)
    {
        SucceedOnce();
        Started(12, B);
        Aborted(14, B);
        Started(20, C);
        Telemetry(21, 2 + advance, C);
        Assert.Equal(closed ? At(21) : null, Last.ResolvedAt);
        Assert.Equal(closed, _robot.OpenIncident is null);
        if (closed)
            Assert.Equal(TimeSpan.FromSeconds(9), Last.Downtime);
    }

    [Fact]
    public void Success_closes_it_even_without_half_a_meter()
    {
        SucceedOnce();
        Started(12, B);
        Aborted(14, B);
        Started(20, C);
        Telemetry(21, 2.1, C);
        Succeeded(22, C);
        Assert.Equal(At(22), Last.ResolvedAt);
    }

    [Fact]
    public void Same_mission_closes_it_by_moving_again()
    {
        SucceedOnce();
        Started(12, B);
        for (var second = 13; second <= 30; second++)
            Telemetry(second, 2, B);
        Telemetry(31, 2.3, B);
        Assert.Null(Last.ResolvedAt);
        Telemetry(32, 2.6, B);
        Assert.Equal(At(32), Last.ResolvedAt);
    }

    [Fact]
    public void Odometer_reset_does_not_close_it_nor_prevent_closing()
    {
        SucceedOnce();
        Started(12, B);
        Aborted(14, B);
        Started(20, C);
        Telemetry(21, 0, C);
        Assert.Null(Last.ResolvedAt);
        Telemetry(22, 0.6, C);
        Assert.Equal(At(22), Last.ResolvedAt);
    }

    [Fact]
    public void Another_abort_before_moving_is_the_same_incident()
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.2, B, near: 0.9);
        Aborted(14, B);
        Started(20, C);
        Telemetry(21, 2.2, C, near: 0.3);
        Aborted(22, C);
        Assert.Equal(Cause.Obstacle, Assert.Single(_history).Cause);
    }

    [Fact]
    public void Fault_after_recovering_is_another_incident()
    {
        SucceedOnce();
        Started(12, B);
        Aborted(14, B);
        Started(20, C);
        Telemetry(21, 3, C);
        Aborted(22, C);
        Assert.Equal(2, _history.Select(incident => incident.Id).Distinct().Count());
        Assert.Null(Last.ResolvedAt);
    }

    // Diagnosis

    [Fact]
    public void Battery_event_is_the_cause()
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.5, B, battery: 60);
        var depleted = Depleted(13.5, B);
        Assert.Equal(Cause.BatteryDepleted, Last.Cause);
        Assert.Equal(depleted, Assert.Single(Last.Evidence).MessageId);
    }

    [Theory]
    [InlineData(5, Cause.BatteryDepleted)]
    [InlineData(5.01, Cause.Unknown)]
    public void Battery_level_at_the_stop_is_enough(double battery, Cause expected)
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.5, B, battery: battery);
        Aborted(14, B);
        Assert.Equal(expected, Last.Cause);
    }

    [Fact]
    public void Battery_that_runs_out_after_the_stop_is_not_the_cause()
    {
        SucceedOnce();
        Started(12, B);
        for (var second = 13; second <= 30; second++)
            Telemetry(second, 2, B);
        Telemetry(31, 2, B, battery: 4);
        Aborted(32, B);
        Assert.Equal(Cause.Unknown, Last.Cause);
    }

    [Theory]
    [InlineData(0.8, Cause.Obstacle)]
    [InlineData(0.799, Cause.Unknown)]
    public void Obstacle_needs_a_high_ratio(double near, Cause expected)
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.5, B, near: 0.95);
        var last = Telemetry(14, 2.5, B, near);
        Aborted(14.5, B);
        Assert.Equal(expected, Last.Cause);
        if (expected == Cause.Obstacle)
            Assert.Equal((last, At(14)), (Assert.Single(Last.Evidence).MessageId, Last.Evidence[0].At));
    }

    [Theory]
    [InlineData(23.9, Cause.Obstacle)]
    [InlineData(24, Cause.Unknown)]
    public void Old_telemetry_does_not_prove_an_obstacle(double abort, Cause expected)
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(14, 2.5, B, near: 0.95);
        Aborted(abort, B);
        Assert.Equal(expected, Last.Cause);
    }

    [Fact]
    public void Configuration_changed_since_the_last_success_is_the_cause()
    {
        SucceedOnce();
        Started(12, B);
        Telemetry(13, 2.5, B);
        var config = Config(14, Changed);
        Aborted(15, B);
        Assert.Equal(Cause.Configuration, Last.Cause);
        var evidence = Assert.Single(Last.Evidence);
        Assert.Equal((config, At(14), "0.22 -> 1.0"), (evidence.MessageId, evidence.At, evidence.Value));
        Assert.Contains("robot_radius", evidence.Description);
        Assert.Contains("last successful mission", evidence.Description);
    }

    [Fact]
    public void Each_changed_key_points_to_the_message_that_changed_it()
    {
        SucceedOnce();
        Started(12, B);
        var first = Config(13, """{"planner.tolerance":0.9,"robot_radius":0.22}""");
        var second = Config(14, """{"planner.tolerance":0.9,"robot_radius":1.0}""");
        Aborted(15, B);
        Assert.Equal([first, second], Last.Evidence.Select(evidence => evidence.MessageId));
    }

    [Fact]
    public void Configuration_restored_before_the_abort_is_not_the_cause()
    {
        SucceedOnce();
        Started(12, B);
        Config(13, Changed);
        Config(14, Original);
        Aborted(15, B);
        Assert.Equal(Cause.Unknown, Last.Cause);
    }

    [Fact]
    public void Configuration_already_used_by_a_successful_mission_is_not_the_cause()
    {
        SucceedOnce();
        Config(12, Changed);
        Started(13, B);
        Succeeded(20, B);
        Started(21, C);
        Aborted(25, C);
        Assert.Equal(Cause.Unknown, Last.Cause);
    }

    [Fact]
    public void Without_a_successful_mission_the_first_configuration_is_the_reference()
    {
        Status(0, true);
        Config(0, Original);
        Config(5, Changed);
        Started(6, A);
        Telemetry(7, 0, A);
        Aborted(8, A);
        Assert.Equal(Cause.Configuration, Last.Cause);
        Assert.Contains("first configuration received", Assert.Single(Last.Evidence).Description);
    }

    [Fact]
    public void Configuration_change_without_abort_is_not_a_cause()
    {
        SucceedOnce();
        Started(12, B);
        Config(13, Changed);
        for (var second = 13; second <= 40; second++)
            Telemetry(second, 2, B);
        Assert.Equal(Cause.Unknown, Assert.Single(_history).Cause);
        Assert.Empty(Last.Evidence);
    }

    [Fact]
    public void Abort_gives_the_cause_to_an_incident_opened_by_lack_of_movement()
    {
        SucceedOnce();
        Started(12, B);
        for (var second = 13; second <= 40; second++)
            Telemetry(second, 2, B, near: 0.95);
        Aborted(40.5, B);
        Assert.Equal([Cause.Unknown, Cause.Obstacle], _history.Select(incident => incident.Cause));
        Assert.Single(_history.Select(incident => (incident.Id, incident.StoppedAt, incident.OpenedAt)).Distinct());
    }

    [Fact]
    public void Two_candidates_are_unknown_and_both_keep_their_evidence()
    {
        SucceedOnce();
        Started(12, B);
        Config(13, Changed);
        Telemetry(14, 2.5, B, near: 0.95);
        Aborted(15, B);
        Assert.Equal(Cause.Unknown, Last.Cause);
        Assert.Equal([Cause.Configuration, Cause.Obstacle], Last.Evidence.Select(evidence => evidence.Cause));
    }

    [Fact]
    public void Snapshot_survives_being_saved()
    {
        SucceedOnce();
        Started(12, B);
        Config(13, Changed);
        for (var second = 14; second <= 40; second++)
            Telemetry(second, 2, B, near: 0.95);
        var saved = RobotSnapshot.FromJson(_robot.ToJson());
        Assert.Equal(_robot.ToJson(), saved.ToJson());
        _robot = saved;
        Aborted(41, B);
        Assert.Equal([Cause.Configuration, Cause.Obstacle], Last.Evidence.Select(evidence => evidence.Cause));
    }
}
