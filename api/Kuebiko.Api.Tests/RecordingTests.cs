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

    [Theory]
    [MemberData(nameof(Expected))]
    public void Recording_goes_through_the_expected_states(string name, RobotState[] expected)
    {
        var options = new DetectionOptions();
        var start = new DateTimeOffset(2027, 1, 10, 14, 0, 0, TimeSpan.Zero);
        var robot = new RobotSnapshot("tb3-01");
        var seen = new HashSet<Guid>();
        var states = new List<RobotState>();
        foreach (var record in Fixture.Load(name))
        {
            var message = MessageParser.Parse(record.Topic, record.Body);
            if (!seen.Add(message.Id))
                continue;
            var receivedAt = start.AddMilliseconds(record.OffsetMs);
            robot = RobotTracker.Apply(robot, message, receivedAt, options).Robot;
            var state = RobotTracker.StateAt(robot, receivedAt, options);
            if (states.Count == 0 || states[^1] != state)
                states.Add(state);
        }
        Assert.Equal(expected, states);
    }
}
