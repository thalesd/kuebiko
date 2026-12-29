using System.Text;
using System.Text.Json.Nodes;
using Kuebiko.Api.Contract;

namespace Kuebiko.Api.Tests;

public sealed record Recorded(int OffsetMs, string Channel, JsonObject Message)
{
    public string Topic =>
        $"{(Channel is "config" or "sensors" ? "kuebiko/v1" : "vda5050/v3")}/ROBOTIS/{(string)Message["serialNumber"]!}/{Channel}";
    public byte[] Body => Encoding.UTF8.GetBytes(Message.ToJsonString());
    public string OrderId => (string?)Message["orderId"] ?? "";
    public long HeaderId => (long)Message["headerId"]!;

    /// <summary>What a state says about its order; null in the other messages and before any order.</summary>
    public string? Phase => OrderId == "" ? null
        : Message["errors"]!.AsArray() is { Count: > 0 } errors ? (string)errors[0]!["errorType"]!
        : Message["nodeStates"]!.AsArray().Count > 0 ? "active" : (string)Message["lastNodeId"]!;
}

public static class Fixture
{
    public static readonly string[] Names =
        ["normal", "battery", "obstacle", "config", "config_and_obstacle", "disconnect", "duplicate_messages"];

    public static List<Recorded> Load(string name) =>
        [.. File.ReadLines(Path.Combine(Folder(), $"{name}.jsonl")).Select(line => JsonNode.Parse(line)!)
            .Select(record => new Recorded(
                (int)record["offsetMs"]!, (string)record["channel"]!, (JsonObject)record["message"]!.DeepClone()))];

    /// <summary>The recording as another robot, with new missions, so that tests can share a database.</summary>
    public static List<Recorded> LoadAs(string name, string robotId)
    {
        var missions = new Dictionary<string, string> { [""] = "" };
        var records = Load(name);
        foreach (var message in records.Select(record => record.Message))
        {
            message["serialNumber"] = robotId;
            if ((string?)message["orderId"] is not { } order)
                continue;
            if (!missions.TryGetValue(order, out var renewed))
                missions[order] = renewed = Guid.NewGuid().ToString();
            message["orderId"] = renewed;
        }
        return records;
    }

    /// <summary>The state messages where a mission begins or ends.</summary>
    public static List<Recorded> Transitions(this List<Recorded> records)
    {
        var result = new List<Recorded>();
        (string, string?) last = ("", null);
        foreach (var record in records.Where(record => record.Channel == "state"))
        {
            if (record.Phase is not null && (record.OrderId, record.Phase) != last)
                result.Add(record);
            last = (record.OrderId, record.Phase);
        }
        return result;
    }

    /// <summary>What the API understands of a recording.</summary>
    public static IEnumerable<(Recorded Record, Translation Translation)> Translate(this IEnumerable<Recorded> records)
    {
        var state = new AdapterState();
        foreach (var record in records)
        {
            var translation = Adapter.Translate(state, MessageParser.Parse(record.Topic, record.Body));
            state = translation.State;
            yield return (record, translation);
        }
    }

    private static string Folder()
    {
        if (Environment.GetEnvironmentVariable("FIXTURES") is { } configured)
            return configured;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(directory!.FullName, "fixtures")))
            directory = directory.Parent;
        return Path.Combine(directory.FullName, "fixtures");
    }
}
