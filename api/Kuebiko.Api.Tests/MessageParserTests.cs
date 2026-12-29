using System.Text;
using System.Text.Json.Nodes;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Tests;

public class MessageParserTests
{
    private static Recorded First(string type) =>
        Fixture.Load("obstacle").First(record => record.Type == type);

    public static TheoryData<string> Recordings => [.. Fixture.Names];

    [Theory]
    [MemberData(nameof(Recordings))]
    public void Every_recorded_message_is_accepted(string name)
    {
        foreach (var record in Fixture.Load(name))
        {
            var message = MessageParser.Parse(record.Topic, record.Body);
            Assert.Equal((string)record.Message["messageId"]!, message.Id.ToString());
            Assert.Equal("tb3-01", message.RobotId);
        }
    }

    [Fact]
    public void Telemetry_keeps_its_values()
    {
        var record = First("telemetry");
        var payload = record.Message["payload"]!;
        payload["missionId"] = "6ec29a10-ec88-43d0-a621-2ac3024a481c";
        payload["pose"] = new JsonObject { ["x"] = 1.2, ["y"] = -0.45, ["yaw"] = 0.31 };
        payload["odometer"] = 14.35;
        payload["linearSpeed"] = 0.18;
        payload["batteryPercent"] = 76.5;
        payload["nearObstacleRatio"] = 0.12;
        var message = Assert.IsType<TelemetryMessage>(MessageParser.Parse(record.Topic, record.Body));
        Assert.Equal(new Telemetry(new Pose(1.2, -0.45, 0.31), 14.35, 0.18, 76.5, 0.12,
            Guid.Parse("6ec29a10-ec88-43d0-a621-2ac3024a481c")), message.Telemetry);
        Assert.Equal(TimeSpan.Zero, message.Timestamp.Offset);
    }

    [Fact]
    public void Abort_keeps_its_reason()
    {
        var record = First("mission_aborted");
        var message = Assert.IsType<EventMessage>(MessageParser.Parse(record.Topic, record.Body));
        Assert.Equal((RobotEventType.MissionAborted, "NO_VALID_PATH (208)"), (message.Type, message.Reason));
    }

    [Theory]
    [InlineData("telemetry", "schemaVersion", "2")]
    [InlineData("telemetry", "timestamp", "\"2027-13-45T14:03:22.120Z\"")]
    [InlineData("telemetry", "payload", "{}")]
    [InlineData("telemetry", "extra", "1")]
    [InlineData("telemetry", "type", "\"status\"")]
    [InlineData("mission_started", "type", "\"mission_aborted\"")] // Without a reason.
    [InlineData("mission_aborted", "type", "\"mission_started\"")] // With a reason.
    [InlineData("status", "payload", "{\"status\":\"asleep\"}")]
    [InlineData("config", "payload", "{\"hash\":\"abc\",\"values\":{\"a\":1}}")]
    public void Message_outside_the_contract_is_refused(string type, string property, string value)
    {
        var record = First(type);
        record.Message[property] = JsonNode.Parse(value);
        Assert.Throws<ContractException>(() => MessageParser.Parse(record.Topic, record.Body));
    }

    [Theory]
    [InlineData("robots/other/telemetry")]
    [InlineData("robots/tb3-01/commands")]
    [InlineData("robots/tb3-01")]
    public void Topic_must_match_the_message(string topic) =>
        Assert.Throws<ContractException>(() => MessageParser.Parse(topic, First("telemetry").Body));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Body_must_be_a_json_object(string body) =>
        Assert.Throws<ContractException>(() =>
            MessageParser.Parse("robots/tb3-01/telemetry", Encoding.UTF8.GetBytes(body)));
}
