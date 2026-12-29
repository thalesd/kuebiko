using Kuebiko.Api.Contract;
using Kuebiko.Api.Detection;
using static Kuebiko.Api.Detection.RobotState;

namespace Kuebiko.Api.Tests;

/// <summary>Every recording, through the parser and the tracker, with the clock of the recording.</summary>
public class RecordingTests
{
    public static TheoryData<string, RobotState[]> Expected => new()
    {
        { "normal", [Idle, Navigating, Idle, Navigating, Idle] },
        { "battery", [Idle, Navigating, Idle, Navigating, Stopped, Navigating, Idle] },
        { "obstacle", [Idle, Navigating, Idle, Navigating, Stopped, Navigating, Idle] },
        { "config", [Idle, Navigating, Idle, Navigating, Stopped, Navigating, Idle] },
        { "config_and_obstacle", [Idle, Navigating, Idle, Navigating, Stopped, Navigating, Idle] },
        { "disconnect", [Idle, Navigating, Idle, Navigating, Offline] },
        { "duplicate_messages", [Idle, Navigating, Idle, Navigating, Stopped, Navigating, Idle] },
    };

    /// <summary>The diagnoses of the only incident, in order; none if there must be no incident.</summary>
    public static TheoryData<string, Cause[], Cause[]> ExpectedIncidents => new()
    {
        { "normal", [], [] },
        { "battery", [Cause.BatteryDepleted], [Cause.BatteryDepleted] },
        { "obstacle", [Cause.Unknown, Cause.Obstacle], [Cause.Obstacle] },
        { "config", [Cause.Unknown, Cause.Configuration], [Cause.Configuration] },
        { "config_and_obstacle", [Cause.Unknown], [Cause.Configuration, Cause.Obstacle] },
        { "disconnect", [], [] },
        { "duplicate_messages", [Cause.BatteryDepleted], [Cause.BatteryDepleted] },
    };

    [Theory]
    [MemberData(nameof(ExpectedIncidents))]
    public void Recording_gives_the_expected_diagnosis(string name, Cause[] diagnoses, Cause[] candidates)
    {
        var history = new List<Incident>();
        Play(name, (outcome, _) =>
        {
            if (outcome.Incident is { } incident)
                history.Add(incident);
        });
        Assert.Equal(diagnoses, history.Select(incident => incident.Cause)
            .Aggregate(new List<Cause>(), (causes, cause) =>
            {
                if (causes.Count == 0 || causes[^1] != cause)
                    causes.Add(cause);
                return causes;
            }));
        if (diagnoses.Length == 0)
            return;
        Assert.Single(history.Select(incident => incident.Id).Distinct());
        Assert.Equal(candidates, history[^1].Evidence.Select(evidence => evidence.Cause).Distinct());
        Assert.InRange(history[^1].Downtime!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(90));
    }

    [Theory]
    [MemberData(nameof(Expected))]
    public void Recording_goes_through_the_expected_states(string name, RobotState[] expected)
    {
        var states = new List<RobotState>();
        Play(name, (outcome, receivedAt) =>
        {
            var state = RobotTracker.StateAt(outcome.Robot, receivedAt, new());
            if (states.Count == 0 || states[^1] != state)
                states.Add(state);
        });
        Assert.Equal(expected, states);
    }

    private static void Play(string name, Action<Outcome, DateTimeOffset> observe)
    {
        var start = new DateTimeOffset(2027, 1, 10, 14, 0, 0, TimeSpan.Zero);
        var robot = new RobotSnapshot("tb3-01");
        var seen = new HashSet<Guid>();
        foreach (var record in Fixture.Load(name))
        {
            var message = MessageParser.Parse(record.Topic, record.Body);
            if (!seen.Add(message.Id))
                continue;
            var receivedAt = start.AddMilliseconds(record.OffsetMs);
            var outcome = RobotMonitor.Process(robot, message, receivedAt, new());
            robot = outcome.Robot;
            observe(outcome, receivedAt);
        }
    }
}
