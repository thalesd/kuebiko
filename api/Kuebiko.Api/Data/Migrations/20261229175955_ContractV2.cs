using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kuebiko.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ContractV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<double>(
                name: "near_obstacle_ratio",
                table: "telemetry",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");

            migrationBuilder.AddColumn<string>(
                name: "adapter",
                table: "robots",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "header_id",
                table: "processed_messages",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "timestamp",
                table: "processed_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "topic",
                table: "processed_messages",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "stopped_earlier",
                table: "incidents",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "adapter",
                table: "robots");

            migrationBuilder.DropColumn(
                name: "header_id",
                table: "processed_messages");

            migrationBuilder.DropColumn(
                name: "timestamp",
                table: "processed_messages");

            migrationBuilder.DropColumn(
                name: "topic",
                table: "processed_messages");

            migrationBuilder.DropColumn(
                name: "stopped_earlier",
                table: "incidents");

            migrationBuilder.AlterColumn<double>(
                name: "near_obstacle_ratio",
                table: "telemetry",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);
        }
    }
}
