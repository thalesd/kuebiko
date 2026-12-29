using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Detection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Kuebiko.Api.Data;

public sealed class RobotRow
{
    public required string Id { get; init; }

    /// <summary>The <see cref="RobotSnapshot"/> after the last message, as JSON.</summary>
    public required string Snapshot { get; set; }

    /// <summary>The <see cref="AdapterState"/> after the same message. Null in a robot last seen with contract v1.</summary>
    public string? Adapter { get; set; }
}

public sealed class MissionRow
{
    public required Guid Id { get; init; }
    public required string RobotId { get; init; }
    public MissionStatus Status { get; set; }

    /// <summary>Null if the API only learned of the mission when it ended.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Reason { get; set; }
}

public sealed class TelemetryRow
{
    public required Guid MessageId { get; init; }
    public required string RobotId { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Yaw { get; init; }
    public double Odometer { get; init; }
    public double LinearSpeed { get; init; }
    public double BatteryPercent { get; init; }
    public double? NearObstacleRatio { get; init; }
    public Guid? MissionId { get; init; }
}

public sealed class RobotEventRow
{
    public required Guid MessageId { get; init; }
    public required string RobotId { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public RobotEventType Type { get; init; }
    public Guid MissionId { get; init; }
    public string? Reason { get; init; }
}

public sealed class ConfigSnapshotRow
{
    public required Guid MessageId { get; init; }
    public required string RobotId { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public required string Hash { get; init; }
    public required string Values { get; init; }
}

public sealed class IncidentRow
{
    public required Guid Id { get; init; }
    public required string RobotId { get; init; }
    public Guid? MissionId { get; init; }
    public DateTimeOffset StoppedAt { get; init; }
    public bool StoppedEarlier { get; init; }
    public DateTimeOffset OpenedAt { get; init; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Cause Cause { get; set; }
    public int RuleVersion { get; set; }
    public List<IncidentEvidenceRow> Evidence { get; } = [];
}

public sealed class IncidentEvidenceRow
{
    public long Id { get; init; }
    public Guid IncidentId { get; init; }
    public Cause Cause { get; init; }
    public required string Description { get; init; }
    public required string Value { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public Guid MessageId { get; init; }
}

public sealed class ProcessedMessageRow
{
    public required Guid MessageId { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }

    // Null in the messages of contract v1.
    public string? Topic { get; init; }
    public long? HeaderId { get; init; }
    public DateTimeOffset? Timestamp { get; init; }
}

public sealed partial class OperationsContext(DbContextOptions<OperationsContext> options) : DbContext(options)
{
    private static readonly JsonSerializerOptions CauseJson = new() { Converters = { new JsonStringEnumConverter() } };

    public DbSet<RobotRow> Robots => Set<RobotRow>();
    public DbSet<MissionRow> Missions => Set<MissionRow>();
    public DbSet<TelemetryRow> Telemetry => Set<TelemetryRow>();
    public DbSet<RobotEventRow> RobotEvents => Set<RobotEventRow>();
    public DbSet<ConfigSnapshotRow> ConfigSnapshots => Set<ConfigSnapshotRow>();
    public DbSet<IncidentRow> Incidents => Set<IncidentRow>();
    public DbSet<ProcessedMessageRow> ProcessedMessages => Set<ProcessedMessageRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<RobotRow>().Property(row => row.Snapshot).HasColumnType("jsonb");
        model.Entity<RobotRow>().Property(row => row.Adapter).HasColumnType("jsonb");
        model.Entity<MissionRow>(mission =>
        {
            mission.Property(row => row.Status).HasConversion<string>();
            mission.HasOne<RobotRow>().WithMany().HasForeignKey(row => row.RobotId);
        });
        model.Entity<TelemetryRow>(telemetry =>
        {
            telemetry.HasKey(row => row.MessageId);
            telemetry.HasIndex(row => new { row.RobotId, row.Timestamp });
            telemetry.HasOne<RobotRow>().WithMany().HasForeignKey(row => row.RobotId);
        });
        model.Entity<RobotEventRow>(robotEvent =>
        {
            robotEvent.HasKey(row => row.MessageId);
            robotEvent.Property(row => row.Type).HasConversion<string>();
            robotEvent.HasIndex(row => new { row.RobotId, row.ReceivedAt });
            robotEvent.HasOne<RobotRow>().WithMany().HasForeignKey(row => row.RobotId);
        });
        model.Entity<ConfigSnapshotRow>(config =>
        {
            config.HasKey(row => row.MessageId);
            config.Property(row => row.Values).HasColumnType("jsonb");
            config.HasIndex(row => new { row.RobotId, row.ReceivedAt });
            config.HasOne<RobotRow>().WithMany().HasForeignKey(row => row.RobotId);
        });
        model.Entity<IncidentRow>(incident =>
        {
            incident.Property(row => row.Cause).HasConversion(CauseConverter);
            incident.HasIndex(row => new { row.RobotId, row.StoppedAt });
            incident.HasIndex(row => row.RobotId, "one_open_incident_per_robot").IsUnique().HasFilter("resolved_at IS NULL");
            incident.HasOne<RobotRow>().WithMany().HasForeignKey(row => row.RobotId);
            incident.HasMany(row => row.Evidence).WithOne().HasForeignKey(row => row.IncidentId);
        });
        model.Entity<IncidentEvidenceRow>(evidence =>
        {
            evidence.ToTable("incident_evidence");
            evidence.Property(row => row.Cause).HasConversion(CauseConverter);
        });
        model.Entity<ProcessedMessageRow>().HasKey(row => row.MessageId);

        foreach (var entity in model.Model.GetEntityTypes())
        {
            entity.SetTableName(SnakeCase(entity.GetTableName()!));
            foreach (var property in entity.GetProperties())
                property.SetColumnName(SnakeCase(property.Name));
        }
    }

    /// <summary>The names of the spec, which are also those of the API.</summary>
    private static readonly ValueConverter<Cause, string> CauseConverter = new(
        cause => JsonSerializer.Serialize(cause, CauseJson).Trim('"'),
        name => JsonSerializer.Deserialize<Cause>($"\"{name}\"", CauseJson));

    private static string SnakeCase(string name) => WordStart().Replace(name, "_$0").ToLowerInvariant();

    [GeneratedRegex("(?<!^)[A-Z]")]
    private static partial Regex WordStart();
}
