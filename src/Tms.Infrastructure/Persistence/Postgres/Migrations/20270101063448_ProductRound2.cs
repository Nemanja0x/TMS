using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ProductRound2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "company_id",
                table: "users",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "commingled",
                table: "tanks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "sublots",
                type: "text",
                nullable: false,
                defaultValue: "Opening");
            // Kako je nastao raniji sublot piše u njegovom poreklu; po tome se razvrstava u promet vlasnika.
            migrationBuilder.Sql("UPDATE sublots SET kind = CASE WHEN origin LIKE 'Prijem %' THEN 'Receipt' WHEN origin LIKE 'Povraćaj %' THEN 'Return' WHEN origin LIKE 'Transfer %' THEN 'Transfer' WHEN origin LIKE 'Poravnanje%' THEN 'Gain' ELSE 'Opening' END");

            migrationBuilder.AddColumn<int>(
                name: "shipment_id",
                table: "sublots",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "stock_owner_id",
                table: "orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "owner_id",
                table: "additive_receipts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "load_requests",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    company_id = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<int>(type: "integer", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    wanted_day = table.Column<DateOnly>(type: "date", nullable: false),
                    delivery_address = table.Column<string>(type: "text", nullable: true),
                    from_own_stock = table.Column<bool>(type: "boolean", nullable: false),
                    reference = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    decided_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    order_id = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_load_requests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ownership_transfers",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    from_owner_id = table.Column<int>(type: "integer", nullable: false),
                    to_owner_id = table.Column<int>(type: "integer", nullable: false),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reference = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    @operator = table.Column<string>(name: "operator", type: "text", nullable: true),
                    created_sublot_id = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    draws = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ownership_transfers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "service_contracts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    customer_id = table.Column<int>(type: "integer", nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    tax_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    prices = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_contracts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "service_statements",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    contract_id = table.Column<int>(type: "integer", nullable: false),
                    contract_number = table.Column<string>(type: "text", nullable: false),
                    customer_id = table.Column<int>(type: "integer", nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    net = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    tax_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    tax = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    total = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    issued_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    issued_by = table.Column<string>(type: "text", nullable: true),
                    cancelled_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<string>(type: "text", nullable: true),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    details = table.Column<string>(type: "jsonb", nullable: true),
                    lines = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_statements", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_transactions_ended_utc",
                table: "transactions",
                column: "ended_utc");

            migrationBuilder.CreateIndex(
                name: "ix_sublots_created_utc",
                table: "sublots",
                column: "created_utc");

            migrationBuilder.CreateIndex(
                name: "ix_load_requests_company_id",
                table: "load_requests",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_load_requests_status",
                table: "load_requests",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_ownership_transfers_at_utc",
                table: "ownership_transfers",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_service_contracts_customer_id",
                table: "service_contracts",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_statements_customer_id_period_from",
                table: "service_statements",
                columns: new[] { "customer_id", "period_from" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "load_requests");

            migrationBuilder.DropTable(
                name: "ownership_transfers");

            migrationBuilder.DropTable(
                name: "service_contracts");

            migrationBuilder.DropTable(
                name: "service_statements");

            migrationBuilder.DropIndex(
                name: "ix_transactions_ended_utc",
                table: "transactions");

            migrationBuilder.DropIndex(
                name: "ix_sublots_created_utc",
                table: "sublots");

            migrationBuilder.DropColumn(
                name: "company_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "commingled",
                table: "tanks");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "sublots");

            migrationBuilder.DropColumn(
                name: "shipment_id",
                table: "sublots");

            migrationBuilder.DropColumn(
                name: "stock_owner_id",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "owner_id",
                table: "additive_receipts");
        }
    }
}
