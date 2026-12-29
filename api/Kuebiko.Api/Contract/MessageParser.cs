using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Kuebiko.Api.Contract;

public sealed class ContractException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A message as it came from MQTT, already checked against its schema.</summary>
/// <param name="Channel">Last part of the topic.</param>
public sealed record ContractMessage(
    string Topic, string Channel, string RobotId, long HeaderId, DateTimeOffset Timestamp, JsonNode Body);

/// <summary>Refuses whatever breaks the schemas in contract/schemas.</summary>
public static class MessageParser
{
    private static readonly Dictionary<string, string> Prefixes = new()
    {
        ["connection"] = "vda5050/v3",
        ["state"] = "vda5050/v3",
        ["visualization"] = "vda5050/v3",
        ["config"] = "kuebiko/v1",
        ["sensors"] = "kuebiko/v1",
    };

    private static readonly Dictionary<string, JsonSchema> Schemas =
        Prefixes.Keys.ToDictionary(channel => channel, LoadSchema);

    /// <summary>What to subscribe to, for every robot.</summary>
    public static IEnumerable<string> TopicFilters => Prefixes.Select(entry => $"{entry.Value}/+/+/{entry.Key}");

    public static ContractMessage Parse(string topic, ReadOnlySpan<byte> body)
    {
        if (topic.Split('/') is not [var name, var version, var manufacturer, var robotId, var channel]
            || !Prefixes.TryGetValue(channel, out var prefix) || $"{name}/{version}" != prefix)
            throw new ContractException($"unexpected topic {topic}");
        try
        {
            var message = JsonNode.Parse(body);
            var result = Schemas[channel].Evaluate(message, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!result.IsValid)
                throw new ContractException($"{topic}: {Describe(result)}");
            if ((string)message!["manufacturer"]! != manufacturer || (string)message["serialNumber"]! != robotId)
                throw new ContractException($"{topic}: message from {message["manufacturer"]}/{message["serialNumber"]}");
            // The standard writes UTC as a Z at the end. Without it, the time would be read as local.
            var time = (string)message["timestamp"]!;
            if (!time.EndsWith('Z'))
                throw new ContractException($"{topic}: timestamp {time} is not in UTC");
            return new(topic, channel, robotId, (long)message["headerId"]!, DateTimeOffset.Parse(time, null), message);
        }
        // The schema accepts dates that do not exist, and JSON may repeat a property.
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException
            or InvalidOperationException or OverflowException)
        {
            throw new ContractException($"{topic}: {exception.Message}", exception);
        }
    }

    private static string Describe(EvaluationResults result) => string.Join("; ", result.Details
        .Where(detail => detail.Errors is not null)
        .SelectMany(detail => detail.Errors!.Values.Select(error => $"{detail.InstanceLocation} {error}")));

    private static JsonSchema LoadSchema(string channel)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"{channel}.schema.json")!;
        using var reader = new StreamReader(stream);
        return JsonSchema.FromText(reader.ReadToEnd());
    }
}
