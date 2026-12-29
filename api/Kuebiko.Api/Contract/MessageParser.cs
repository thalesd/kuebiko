using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Kuebiko.Api.Contract;

public sealed class ContractException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Turns an MQTT message into a typed one, refusing whatever breaks the schemas in contract/schemas.</summary>
public static class MessageParser
{
    private static readonly Dictionary<string, JsonSchema> Schemas =
        new[] { "telemetry", "events", "config", "status" }.ToDictionary(channel => channel, LoadSchema);

    public static RobotMessage Parse(string topic, ReadOnlySpan<byte> body)
    {
        if (topic.Split('/') is not ["robots", var robotId, var channel] || !Schemas.TryGetValue(channel, out var schema))
            throw new ContractException($"unexpected topic {topic}");
        try
        {
            var message = JsonNode.Parse(body);
            var result = schema.Evaluate(message, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!result.IsValid)
                throw new ContractException($"{topic}: {Describe(result)}");
            var parsed = Read(channel, message!);
            return parsed.RobotId == robotId
                ? parsed
                : throw new ContractException($"{topic}: message from {parsed.RobotId}");
        }
        // The schema accepts dates that do not exist, and JSON may repeat a property.
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException)
        {
            throw new ContractException($"{topic}: {exception.Message}", exception);
        }
    }

    private static RobotMessage Read(string channel, JsonNode message)
    {
        var id = Guid.Parse((string)message["messageId"]!);
        var robotId = (string)message["robotId"]!;
        var timestamp = DateTimeOffset.Parse((string)message["timestamp"]!, null);
        var payload = message["payload"]!;
        return channel switch
        {
            "telemetry" => new TelemetryMessage(id, robotId, timestamp, new Telemetry(
                new Pose((double)payload["pose"]!["x"]!, (double)payload["pose"]!["y"]!, (double)payload["pose"]!["yaw"]!),
                (double)payload["odometer"]!, (double)payload["linearSpeed"]!, (double)payload["batteryPercent"]!,
                (double)payload["nearObstacleRatio"]!,
                payload["missionId"] is { } mission ? Guid.Parse((string)mission!) : null)),
            "events" => new EventMessage(id, robotId, timestamp, EventType((string)message["type"]!),
                Guid.Parse((string)payload["missionId"]!), (string?)payload["reason"]),
            "config" => new ConfigMessage(id, robotId, timestamp, (string)payload["hash"]!,
                payload["values"]!.ToJsonString()),
            "status" => new StatusMessage(id, robotId, timestamp, (string)payload["status"]! == "online"),
            _ => throw new InvalidOperationException(channel),
        };
    }

    private static RobotEventType EventType(string type) => type switch
    {
        "mission_started" => RobotEventType.MissionStarted,
        "mission_succeeded" => RobotEventType.MissionSucceeded,
        "mission_aborted" => RobotEventType.MissionAborted,
        "battery_depleted" => RobotEventType.BatteryDepleted,
        _ => throw new InvalidOperationException(type),
    };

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
