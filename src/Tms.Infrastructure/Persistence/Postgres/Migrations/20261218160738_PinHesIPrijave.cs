using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PinHesIPrijave : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // RUČNO IZMENJENO. Alat je ovde predložio preimenovanje kolone pin u pin_hash, čime bi čitljivi PIN-ovi ostali u
            // koloni za heš. Heš se ne može izračunati u SQL-u, pa se stara kolona samo sklanja u pin_legacy, a servis pri
            // prvom pokretanju (EfBootstrap.HashLegacyPinsAsync) svaki PIN prevede u heš i tu kolonu obriše.
            migrationBuilder.RenameColumn(
                name: "pin",
                table: "persons",
                newName: "pin_legacy");

            migrationBuilder.AddColumn<string>(
                name: "pin_hash",
                table: "persons",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sign_in_events",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<int>(type: "integer", nullable: true),
                    username = table.Column<string>(type: "text", nullable: false),
                    client_address = table.Column<string>(type: "text", nullable: true),
                    client_agent = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sign_in_events", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sign_in_events_at_utc",
                table: "sign_in_events",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_sign_in_events_user_id_at_utc",
                table: "sign_in_events",
                columns: new[] { "user_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_sign_in_events_username",
                table: "sign_in_events",
                column: "username");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sign_in_events");

            // PIN-ovi se iz heša ne mogu vratiti: posle povratka na staru šemu osobe nemaju PIN.
            migrationBuilder.DropColumn(
                name: "pin_hash",
                table: "persons");

            migrationBuilder.Sql("ALTER TABLE persons DROP COLUMN IF EXISTS pin_legacy;");

            migrationBuilder.AddColumn<string>(
                name: "pin",
                table: "persons",
                type: "text",
                nullable: true);
        }
    }
}
