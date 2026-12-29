using System.Text;
using System.Text.Json.Nodes;

namespace Kuebiko.Api.Tests;

public sealed record Recorded(int OffsetMs, string Channel, JsonObject Message)
{
    public string Type => (string)Message["type"]!;
    public string Topic => $"robots/{(string)Message["robotId"]!}/{Channel}";
    public byte[] Body => Encoding.UTF8.GetBytes(Message.ToJsonString());
}

public static class Fixture
{
    public static readonly string[] Names =
        ["normal", "battery", "obstacle", "config", "config_and_obstacle", "disconnect", "duplicate_messages"];

    public static List<Recorded> Load(string name) =>
        [.. File.ReadLines(Path.Combine(Folder(), $"{name}.jsonl")).Select(line => JsonNode.Parse(line)!)
            .Select(record => new Recorded(
                (int)record["offsetMs"]!, (string)record["channel"]!, (JsonObject)record["message"]!.DeepClone()))];

    /// <summary>The recording as another robot, with new ids, so that tests can share a database.</summary>
    public static List<Recorded> LoadAs(string name, string robotId)
    {
        var ids = new Dictionary<string, string>();
        string Renew(JsonNode id) =>
            ids.TryGetValue((string)id!, out var known) ? known : ids[(string)id!] = Guid.NewGuid().ToString();

        var records = Load(name);
        foreach (var message in records.Select(record => record.Message))
        {
            message["robotId"] = robotId;
            message["messageId"] = Renew(message["messageId"]!);
            if (message["payload"]!["missionId"] is { } mission)
                message["payload"]!["missionId"] = Renew(mission);
        }
        return records;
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
