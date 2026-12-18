using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class BlokadaPinaIRokLozinke : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "must_change_password",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "password_changed_utc",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            // RUČNO IZMENJENO: alat nije zadao podrazumevanu vrednost, pa dodavanje obavezne kolone ne bi prošlo nad tabelom
            // u kojoj već ima korisnika. Postojeći korisnici dobijaju praznu istoriju lozinki.
            migrationBuilder.AddColumn<List<string>>(
                name: "password_history",
                table: "users",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            // RUČNO DODATO: postojećim korisnicima rok važenja lozinke teče od nadogradnje, ne od neodređenog trenutka u prošlosti.
            // Niko od njih se ne primorava na promenu lozinke samom nadogradnjom (must_change_password ostaje false).
            migrationBuilder.Sql("UPDATE users SET password_changed_utc = now();");

            migrationBuilder.AddColumn<int>(
                name: "pin_failed_attempts",
                table: "persons",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "pin_locked_until_utc",
                table: "persons",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "must_change_password",
                table: "users");

            migrationBuilder.DropColumn(
                name: "password_changed_utc",
                table: "users");

            migrationBuilder.DropColumn(
                name: "password_history",
                table: "users");

            migrationBuilder.DropColumn(
                name: "pin_failed_attempts",
                table: "persons");

            migrationBuilder.DropColumn(
                name: "pin_locked_until_utc",
                table: "persons");
        }
    }
}
