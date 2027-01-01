using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ProductRound3 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "balance_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tank_id = table.Column<int>(type: "integer", nullable: true),
                    material_id = table.Column<int>(type: "integer", nullable: true),
                    allowance_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    allowance_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    standing_loss_permille = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    filling_loss_permille = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_balance_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "daily_balances",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    opening_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closing_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    opening_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    receipts = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    returns = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    transfer_in = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    dispatches = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    transfer_out = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    closing_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    difference = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    allowed = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    booked_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    book_difference = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    opening_temperature_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    closing_temperature_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    review_cause = table.Column<string>(type: "text", nullable: true),
                    review_note = table.Column<string>(type: "text", nullable: true),
                    reviewed_by = table.Column<string>(type: "text", nullable: true),
                    reviewed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    parts = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_daily_balances", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "meter_calibrations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    meter_id = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    factor_before = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    ratio = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    error_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    spread_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    passed = table.Column<bool>(type: "boolean", nullable: false),
                    factor_after = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    certificate_number = table.Column<string>(type: "text", nullable: true),
                    performed_by = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    volume_since_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    effect_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    @operator = table.Column<string>(name: "operator", type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    runs = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_meter_calibrations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "meters",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    arm_id = table.Column<int>(type: "integer", nullable: true),
                    manufacturer = table.Column<string>(type: "text", nullable: true),
                    serial_number = table.Column<string>(type: "text", nullable: true),
                    applied_factor = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    allowed_error_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    allowed_spread_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    interval_months = table.Column<int>(type: "integer", nullable: false),
                    interval_volume_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    warn_days = table.Column<int>(type: "integer", nullable: false),
                    block_when_expired = table.Column<bool>(type: "boolean", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_meters", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_daily_balances_status",
                table: "daily_balances",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_daily_balances_tank_id_day",
                table: "daily_balances",
                columns: new[] { "tank_id", "day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_meter_calibrations_meter_id_at_utc",
                table: "meter_calibrations",
                columns: new[] { "meter_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_meters_arm_id",
                table: "meters",
                column: "arm_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "balance_rules");

            migrationBuilder.DropTable(
                name: "daily_balances");

            migrationBuilder.DropTable(
                name: "meter_calibrations");

            migrationBuilder.DropTable(
                name: "meters");
        }
    }
}
