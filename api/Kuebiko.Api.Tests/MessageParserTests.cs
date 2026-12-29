using System.Text;
using System.Text.Json.Nodes;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Tests;

public class MessageParserTests
{
    private static Recorded First(string channel) =>
        Fixture.Load("obstacle").First(record => record.Channel == channel);

    public static TheoryData<string> Recordings => [.. Fixture.Names];

    [Theory]
    [MemberData(nameof(Recordings))]
    public void Every_recorded_message_is_accepted(string name)
    {
        foreach (var record in Fixture.Load(name))
        {
            var message = MessageParser.Parse(record.Topic, record.Body);
            Assert.Equal((record.Channel, "tb3-01", record.HeaderId), (message.Channel, message.RobotId, message.HeaderId));
            Assert.Equal(TimeSpan.Zero, message.Timestamp.Offset);
        }
    }

    [Theory]
    [InlineData("state", "timestamp", "\"2027-13-45T14:03:22.120Z\"")]
    [InlineData("state", "timestamp", "\"2027-01-10T14:03:22.120\"")]
    [InlineData("state", "headerId", "-1")]
    [InlineData("state", "nodeStates", "null")]
    [InlineData("state", "powerSupply", "{\"stateOfCharge\":101,\"charging\":false}")]
    [InlineData("connection", "connectionState", "\"ASLEEP\"")]
    [InlineData("visualization", "referenceStateHeaderId", "\"120\"")]
    [InlineData("sensors", "version", "\"2.0.0\"")]
    [InlineData("sensors", "laser", "{}")]
    [InlineData("sensors", "extra", "1")]
    [InlineData("config", "hash", "\"abc\"")]
    [InlineData("config", "values", "{}")]
    public void Message_outside_the_contract_is_refused(string channel, string property, string value)
    {
        var record = First(channel);
        record.Message[property] = JsonNode.Parse(value);
        Assert.Throws<ContractException>(() => MessageParser.Parse(record.Topic, record.Body));
    }

    [Theory]
    [InlineData("kuebiko/v1/ROBOTIS/other/sensors")]
    [InlineData("kuebiko/v1/ACME/tb3-01/sensors")]
    [InlineData("vda5050/v3/ROBOTIS/tb3-01/sensors")] // Not a topic of the standard.
    [InlineData("kuebiko/v2/ROBOTIS/tb3-01/sensors")]
    [InlineData("vda5050/v3/ROBOTIS/tb3-01/order")]
    [InlineData("robots/tb3-01/telemetry")]
    public void Topic_must_match_the_message(string topic) =>
        Assert.Throws<ContractException>(() => MessageParser.Parse(topic, First("sensors").Body));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Body_must_be_a_json_object(string body) =>
        Assert.Throws<ContractException>(() =>
            MessageParser.Parse("vda5050/v3/ROBOTIS/tb3-01/state", Encoding.UTF8.GetBytes(body)));
}
