using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kuebiko.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Incidents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "snapshot",
                table: "robots",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            // Keeps what is known of each robot: the broker's retained messages were already processed and would be ignored.
            migrationBuilder.Sql("""
                UPDATE robots SET snapshot = jsonb_build_object(
                    'Id', id, 'Connected', connected, 'LastSeenAt', last_seen_at, 'ActiveMissionId', active_mission_id,
                    'MissionStartedAt', mission_started_at, 'LastMissionId', last_mission_id, 'Halted', halted,
                    'Config', COALESCE((
                        SELECT jsonb_object_agg(setting.key, jsonb_build_object(
                            'Value', setting.value::text, 'At', config.timestamp, 'MessageId', config.message_id))
                        FROM (SELECT * FROM config_snapshots WHERE robot_id = robots.id ORDER BY received_at DESC LIMIT 1) config,
                            jsonb_each(config."values") setting), '{}'),
                    'ReferenceConfig', COALESCE((
                        SELECT jsonb_object_agg(setting.key, setting.value::text)
                        FROM (SELECT * FROM config_snapshots WHERE robot_id = robots.id ORDER BY received_at DESC LIMIT 1) config,
                            jsonb_each(config."values") setting), '{}'));
                """);

            migrationBuilder.DropIndex(
                name: "IX_telemetry_robot_id_received_at",
                table: "telemetry");

            migrationBuilder.DropColumn(
                name: "active_mission_id",
                table: "robots");

            migrationBuilder.DropColumn(
                name: "connected",
                table: "robots");

            migrationBuilder.DropColumn(
                name: "halted",
                table: "robots");

            migrationBuilder.DropColumn(
                name: "last_mission_id",
                table: "robots");

            migrationBuilder.DropColumn(
                name: "last_seen_at",
                table: "robots");

            migrationBuilder.DropColumn(
                name: "mission_started_at",
                table: "robots");


            migrationBuilder.CreateTable(
                name: "incidents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    robot_id = table.Column<string>(type: "text", nullable: false),
                    mission_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cause = table.Column<string>(type: "text", nullable: false),
                    rule_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_incidents", x => x.id);
                    table.ForeignKey(
                        name: "FK_incidents_robots_robot_id",
                        column: x => x.robot_id,
                        principalTable: "robots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "incident_evidence",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    incident_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cause = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "text", nullable: false),
                    timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_incident_evidence", x => x.id);
                    table.ForeignKey(
                        name: "FK_incident_evidence_incidents_incident_id",
                        column: x => x.incident_id,
                        principalTable: "incidents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_telemetry_robot_id_timestamp",
                table: "telemetry",
                columns: new[] { "robot_id", "timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_incident_evidence_incident_id",
                table: "incident_evidence",
                column: "incident_id");

            migrationBuilder.CreateIndex(
                name: "IX_incidents_robot_id_stopped_at",
                table: "incidents",
                columns: new[] { "robot_id", "stopped_at" });

            migrationBuilder.CreateIndex(
                name: "one_open_incident_per_robot",
                table: "incidents",
                column: "robot_id",
                unique: true,
                filter: "resolved_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "incident_evidence");

            migrationBuilder.DropTable(
                name: "incidents");

            migrationBuilder.DropIndex(
                name: "IX_telemetry_robot_id_timestamp",
                table: "telemetry");

            migrationBuilder.DropColumn(
                name: "snapshot",
                table: "robots");

            migrationBuilder.AddColumn<Guid>(
                name: "active_mission_id",
                table: "robots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "connected",
                table: "robots",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "halted",
                table: "robots",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "last_mission_id",
                table: "robots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_seen_at",
                table: "robots",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "mission_started_at",
                table: "robots",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_telemetry_robot_id_received_at",
                table: "telemetry",
                columns: new[] { "robot_id", "received_at" });
        }
    }
}
