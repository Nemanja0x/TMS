using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ProductRound6 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "country_pack",
                table: "terminal_settings",
                type: "text",
                nullable: false,
                defaultValue: "GEN");

            migrationBuilder.AddColumn<string>(
                name: "excise_number",
                table: "terminal_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "truck_check_required",
                table: "terminal_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "duty_suspended",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "bio_kind",
                table: "materials",
                type: "text",
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<decimal>(
                name: "bio_percent",
                table: "materials",
                type: "numeric(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "excise_number",
                table: "companies",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bio_claims",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    owner_id = table.Column<int>(type: "integer", nullable: false),
                    partner_id = table.Column<int>(type: "integer", nullable: false),
                    quantity_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    ghg_g_per_mj = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    energy_mj = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    document_id = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    parts = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bio_claims", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bio_lots",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    received_on = table.Column<DateOnly>(type: "date", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    owner_id = table.Column<int>(type: "integer", nullable: false),
                    supplier_id = table.Column<int>(type: "integer", nullable: true),
                    feedstock = table.Column<string>(type: "text", nullable: false),
                    country = table.Column<string>(type: "text", nullable: true),
                    scheme = table.Column<string>(type: "text", nullable: true),
                    quantity_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    mj_per_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    ghg_g_per_mj = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    double_counting = table.Column<bool>(type: "boolean", nullable: false),
                    revoked = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bio_lots", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "credential_types",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    unit_kinds = table.Column<int[]>(type: "integer[]", nullable: false),
                    groups = table.Column<int[]>(type: "integer[]", nullable: false),
                    blocking = table.Column<bool>(type: "boolean", nullable: false),
                    warn_days = table.Column<int>(type: "integer", nullable: false),
                    valid_months = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_credential_types", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "credentials",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    type_id = table.Column<int>(type: "integer", nullable: false),
                    subject_id = table.Column<int>(type: "integer", nullable: false),
                    number = table.Column<string>(type: "text", nullable: true),
                    issued_by = table.Column<string>(type: "text", nullable: true),
                    issued_on = table.Column<DateOnly>(type: "date", nullable: true),
                    valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    revoked = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_credentials", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "excise_documents",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    direction = table.Column<string>(type: "text", nullable: false),
                    shipment_id = table.Column<int>(type: "integer", nullable: false),
                    partner_id = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<int>(type: "integer", nullable: true),
                    material_id = table.Column<int>(type: "integer", nullable: true),
                    quantity_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    mass_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    fiscal_code = table.Column<string>(type: "text", nullable: true),
                    consignor_number = table.Column<string>(type: "text", nullable: true),
                    consignee_number = table.Column<string>(type: "text", nullable: true),
                    official_number = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    report_due = table.Column<DateOnly>(type: "date", nullable: true),
                    reported_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    received_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_excise_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "excise_rates",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    product_id = table.Column<int>(type: "integer", nullable: false),
                    fiscal_code = table.Column<string>(type: "text", nullable: false),
                    rate_per1000 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_excise_rates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "truck_checks",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    shipment_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    items = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_truck_checks", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bio_lots_number",
                table: "bio_lots",
                column: "number");

            migrationBuilder.CreateIndex(
                name: "ix_credentials_type_id_subject_id",
                table: "credentials",
                columns: new[] { "type_id", "subject_id" });

            migrationBuilder.CreateIndex(
                name: "ix_excise_documents_shipment_id",
                table: "excise_documents",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_excise_documents_status",
                table: "excise_documents",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_excise_rates_product_id_valid_from",
                table: "excise_rates",
                columns: new[] { "product_id", "valid_from" });

            migrationBuilder.CreateIndex(
                name: "ix_truck_checks_shipment_id",
                table: "truck_checks",
                column: "shipment_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bio_claims");

            migrationBuilder.DropTable(
                name: "bio_lots");

            migrationBuilder.DropTable(
                name: "credential_types");

            migrationBuilder.DropTable(
                name: "credentials");

            migrationBuilder.DropTable(
                name: "excise_documents");

            migrationBuilder.DropTable(
                name: "excise_rates");

            migrationBuilder.DropTable(
                name: "truck_checks");

            migrationBuilder.DropColumn(
                name: "country_pack",
                table: "terminal_settings");

            migrationBuilder.DropColumn(
                name: "excise_number",
                table: "terminal_settings");

            migrationBuilder.DropColumn(
                name: "truck_check_required",
                table: "terminal_settings");

            migrationBuilder.DropColumn(
                name: "duty_suspended",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "bio_kind",
                table: "materials");

            migrationBuilder.DropColumn(
                name: "bio_percent",
                table: "materials");

            migrationBuilder.DropColumn(
                name: "excise_number",
                table: "companies");
        }
    }
}
