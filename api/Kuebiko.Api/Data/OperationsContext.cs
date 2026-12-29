using System.Text.RegularExpressions;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Detection;
using Microsoft.EntityFrameworkCore;

namespace Kuebiko.Api.Data;

/// <summary>What must survive a restart of the API. The odometer samples come back from the telemetry table.</summary>
public sealed class RobotRow
{
    public required string Id { get; init; }
    public bool Connected { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public Guid? ActiveMissionId { get; set; }
    public DateTimeOffset? MissionStartedAt { get; set; }
    public Guid? LastMissionId { get; set; }
    public bool Halted { get; set; }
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
    public double NearObstacleRatio { get; init; }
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

public sealed class ProcessedMessageRow
{
    public required Guid MessageId { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
}

public sealed partial class OperationsContext(DbContextOptions<OperationsContext> options) : DbContext(options)
{
    public DbSet<RobotRow> Robots => Set<RobotRow>();
    public DbSet<MissionRow> Missions => Set<MissionRow>();
    public DbSet<TelemetryRow> Telemetry => Set<TelemetryRow>();
    public DbSet<RobotEventRow> RobotEvents => Set<RobotEventRow>();
    public DbSet<ConfigSnapshotRow> ConfigSnapshots => Set<ConfigSnapshotRow>();
    public DbSet<ProcessedMessageRow> ProcessedMessages => Set<ProcessedMessageRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<MissionRow>(mission =>
        {
            mission.Property(row => row.Status).HasConversion<string>();
            mission.HasOne<RobotRow>().WithMany().HasForeignKey(row => row.RobotId);
        });
        model.Entity<TelemetryRow>(telemetry =>
        {
            telemetry.HasKey(row => row.MessageId);
            telemetry.HasIndex(row => new { row.RobotId, row.ReceivedAt });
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
        model.Entity<ProcessedMessageRow>().HasKey(row => row.MessageId);

        foreach (var entity in model.Model.GetEntityTypes())
        {
            entity.SetTableName(SnakeCase(entity.GetTableName()!));
            foreach (var property in entity.GetProperties())
                property.SetColumnName(SnakeCase(property.Name));
        }
    }

    private static string SnakeCase(string name) => WordStart().Replace(name, "_$0").ToLowerInvariant();

    [GeneratedRegex("(?<!^)[A-Z]")]
    private static partial Regex WordStart();
}
