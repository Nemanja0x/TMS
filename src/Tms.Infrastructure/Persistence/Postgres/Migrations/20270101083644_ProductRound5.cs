using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ProductRound5 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "reference",
                table: "sublots",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "berths",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    max_length_m = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    max_draft_m = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    max_deadweight_t = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    material_ids = table.Column<List<int>>(type: "integer[]", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_berths", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bulk_movements",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<int>(type: "integer", nullable: false),
                    line = table.Column<int>(type: "integer", nullable: false),
                    direction = table.Column<string>(type: "text", nullable: false),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    owner_id = table.Column<int>(type: "integer", nullable: false),
                    @interface = table.Column<bool>(name: "interface", type: "boolean", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ended_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    tank_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    meter_open_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    meter_close_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    meter_factor = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    meter_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    ticket_number = table.Column<string>(type: "text", nullable: true),
                    density15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    basis = table.Column<string>(type: "text", nullable: false),
                    booked_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    booked_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    transaction_id = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    @operator = table.Column<string>(name: "operator", type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    end = table.Column<string>(type: "jsonb", nullable: true),
                    start = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bulk_movements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "checklist_templates",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    questions = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checklist_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_batches",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    pipeline_id = table.Column<int>(type: "integer", nullable: false),
                    carrier_number = table.Column<string>(type: "text", nullable: true),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    direction = table.Column<string>(type: "text", nullable: false),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    owner_id = table.Column<int>(type: "integer", nullable: false),
                    nominated_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    tank_id = table.Column<int>(type: "integer", nullable: true),
                    planned_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    carrier_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    carrier_ticket = table.Column<string>(type: "text", nullable: true),
                    completed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_batches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "pipelines",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    operator_id = table.Column<int>(type: "integer", nullable: true),
                    rate_m3h = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    allowed_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipelines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vessel_calls",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    vessel_id = table.Column<int>(type: "integer", nullable: false),
                    berth_id = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    voyage = table.Column<string>(type: "text", nullable: true),
                    agent = table.Column<string>(type: "text", nullable: true),
                    eta_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    planned_hours = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    ready_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    berthed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    hoses_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    hoses_off_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    departed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    allowed_hours = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    notice_hours = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    demurrage_per_day = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    despatch_per_day = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    once_on_demurrage = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    cargo = table.Column<string>(type: "jsonb", nullable: true),
                    checklist = table.Column<string>(type: "jsonb", nullable: true),
                    stoppages = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vessel_calls", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vessels",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    registration_number = table.Column<string>(type: "text", nullable: true),
                    kind = table.Column<string>(type: "text", nullable: false),
                    flag = table.Column<string>(type: "text", nullable: true),
                    length_m = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    draft_m = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    deadweight_t = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    inspection_valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    blocked = table.Column<bool>(type: "boolean", nullable: false),
                    block_reason = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vessels", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bulk_movements_source_source_id",
                table: "bulk_movements",
                columns: new[] { "source", "source_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bulk_movements_tank_id_status",
                table: "bulk_movements",
                columns: new[] { "tank_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_batches_pipeline_id_status",
                table: "pipeline_batches",
                columns: new[] { "pipeline_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_vessel_calls_status",
                table: "vessel_calls",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_vessel_calls_vessel_id",
                table: "vessel_calls",
                column: "vessel_id");

            migrationBuilder.CreateIndex(
                name: "ix_vessels_registration_number",
                table: "vessels",
                column: "registration_number");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "berths");

            migrationBuilder.DropTable(
                name: "bulk_movements");

            migrationBuilder.DropTable(
                name: "checklist_templates");

            migrationBuilder.DropTable(
                name: "pipeline_batches");

            migrationBuilder.DropTable(
                name: "pipelines");

            migrationBuilder.DropTable(
                name: "vessel_calls");

            migrationBuilder.DropTable(
                name: "vessels");

            migrationBuilder.DropColumn(
                name: "reference",
                table: "sublots");
        }
    }
}
