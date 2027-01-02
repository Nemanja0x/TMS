using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tms.Infrastructure.Persistence.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ProductRounds10To17 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "blend_formulas",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    parts = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_blend_formulas", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "blend_orders",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    mixing_minutes = table.Column<int>(type: "integer", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    approved_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    approved_by = table.Column<string>(type: "text", nullable: true),
                    approval_reason = table.Column<string>(type: "text", nullable: true),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    pumped_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    mixed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    released_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    test_id = table.Column<int>(type: "integer", nullable: true),
                    measured_start_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    measured_end_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    cancelled_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    components = table.Column<string>(type: "jsonb", nullable: true),
                    estimates = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_blend_orders", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "blend_property_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    property = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    points = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_blend_property_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "blend_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    separate_approver = table.Column<bool>(type: "boolean", nullable: false),
                    previous_cargo_check = table.Column<bool>(type: "boolean", nullable: false),
                    line_share_tolerance = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    additive_tolerance_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_blend_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cargo_declarations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    unit_id = table.Column<int>(type: "integer", nullable: false),
                    compartment_no = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<int>(type: "integer", nullable: true),
                    cargo = table.Column<string>(type: "text", nullable: true),
                    unloaded_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cleaning_certificate = table.Column<string>(type: "text", nullable: true),
                    cleaned_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    declared_by = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cargo_declarations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cargo_mix_bans",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<string>(type: "text", nullable: false),
                    first_product_id = table.Column<int>(type: "integer", nullable: false),
                    second_product_id = table.Column<int>(type: "integer", nullable: false),
                    allowed_after_cleaning = table.Column<bool>(type: "boolean", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cargo_mix_bans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "compatibility_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    previous_material_id = table.Column<int>(type: "integer", nullable: false),
                    next_material_id = table.Column<int>(type: "integer", nullable: false),
                    scope = table.Column<string>(type: "text", nullable: false),
                    verdict = table.Column<string>(type: "text", nullable: false),
                    steps = table.Column<List<string>>(type: "text[]", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_compatibility_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cutover_confirmations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    key = table.Column<string>(type: "text", nullable: false),
                    title = table.Column<string>(type: "text", nullable: true),
                    confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    by = table.Column<string>(type: "text", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cutover_confirmations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_hazards",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    product_id = table.Column<int>(type: "integer", nullable: true),
                    material_id = table.Column<int>(type: "integer", nullable: true),
                    source = table.Column<string>(type: "text", nullable: true),
                    example = table.Column<bool>(type: "boolean", nullable: false),
                    confirmed_by = table.Column<string>(type: "text", nullable: true),
                    confirmed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_hazards", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_messages",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    note_id = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<string>(type: "text", nullable: false),
                    xml = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    first_sent_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    next_attempt_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    error = table.Column<string>(type: "text", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_messages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_note_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    enabled_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    auto_send = table.Column<bool>(type: "boolean", nullable: false),
                    exit_waits = table.Column<bool>(type: "boolean", nullable: false),
                    confirm_working_days = table.Column<int>(type: "integer", nullable: false),
                    receipt_days = table.Column<int>(type: "integer", nullable: false),
                    answer_days = table.Column<int>(type: "integer", nullable: false),
                    paper_working_days = table.Column<int>(type: "integer", nullable: false),
                    validity_days = table.Column<int>(type: "integer", nullable: false),
                    warn_days = table.Column<int>(type: "integer", nullable: false),
                    start_minutes = table.Column<int>(type: "integer", nullable: false),
                    travel_hours = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_note_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_notes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    direction = table.Column<string>(type: "text", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: false),
                    shipment_id = table.Column<int>(type: "integer", nullable: true),
                    partner_id = table.Column<int>(type: "integer", nullable: true),
                    carrier_id = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    transport = table.Column<string>(type: "text", nullable: false),
                    vehicle = table.Column<string>(type: "text", nullable: true),
                    driver_first_name = table.Column<string>(type: "text", nullable: true),
                    driver_last_name = table.Column<string>(type: "text", nullable: true),
                    order_reference = table.Column<string>(type: "text", nullable: true),
                    remark = table.Column<string>(type: "text", nullable: true),
                    hazard_text = table.Column<string>(type: "text", nullable: true),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    planned_start_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    planned_end_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    issued_on = table.Column<DateOnly>(type: "date", nullable: true),
                    sent_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    receipt_started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    confirmed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    receipt_number = table.Column<string>(type: "text", nullable: true),
                    receipt_official_id = table.Column<string>(type: "text", nullable: true),
                    receipt_issued_on = table.Column<DateOnly>(type: "date", nullable: true),
                    receipt_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    receipt_automatic = table.Column<bool>(type: "boolean", nullable: false),
                    receipt_answer = table.Column<bool>(type: "boolean", nullable: true),
                    official_id = table.Column<string>(type: "text", nullable: true),
                    simulated = table.Column<bool>(type: "boolean", nullable: false),
                    paper_number = table.Column<string>(type: "text", nullable: true),
                    paper_reason = table.Column<string>(type: "text", nullable: true),
                    paper_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    paper_entered_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    view_attachment_id = table.Column<int>(type: "integer", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    error_text = table.Column<string>(type: "text", nullable: true),
                    error_in = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    carrier = table.Column<string>(type: "jsonb", nullable: true),
                    from = table.Column<string>(type: "jsonb", nullable: false),
                    history = table.Column<string>(type: "jsonb", nullable: true),
                    lines = table.Column<string>(type: "jsonb", nullable: true),
                    receiver = table.Column<string>(type: "jsonb", nullable: false),
                    sender = table.Column<string>(type: "jsonb", nullable: false),
                    to = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_notes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_parties",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    company_id = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_parties", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_sync",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    read_to = table.Column<DateOnly>(type: "date", nullable: false),
                    read_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    error = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_sync", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "document_seals",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "text", nullable: false),
                    document_id = table.Column<int>(type: "integer", nullable: false),
                    shipment_id = table.Column<int>(type: "integer", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: false),
                    issued_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_seals", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "document_signatures",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    document_id = table.Column<int>(type: "integer", nullable: false),
                    shipment_id = table.Column<int>(type: "integer", nullable: false),
                    document_title = table.Column<string>(type: "text", nullable: false),
                    signer_name = table.Column<string>(type: "text", nullable: false),
                    signer_id = table.Column<int>(type: "integer", nullable: true),
                    drawing = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    pin_checked = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_signatures", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "driver_app_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    public_url = table.Column<string>(type: "text", nullable: true),
                    link_hours = table.Column<int>(type: "integer", nullable: false),
                    check_in_from_phone = table.Column<bool>(type: "boolean", nullable: false),
                    safety_text = table.Column<string>(type: "text", nullable: true),
                    safety_text_en = table.Column<string>(type: "text", nullable: true),
                    safety_version = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_driver_app_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "driver_links",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    shipment_id = table.Column<int>(type: "integer", nullable: true),
                    appointment_id = table.Column<int>(type: "integer", nullable: true),
                    driver_id = table.Column<int>(type: "integer", nullable: true),
                    vehicle_id = table.Column<int>(type: "integer", nullable: true),
                    token_hash = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    expires_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_used_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_driver_links", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "emcs_drafts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<string>(type: "text", nullable: false),
                    excise_document_id = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<int>(type: "integer", nullable: true),
                    reference = table.Column<string>(type: "text", nullable: false),
                    language = table.Column<string>(type: "text", nullable: false),
                    sender_country = table.Column<string>(type: "text", nullable: true),
                    dispatch_warehouse = table.Column<string>(type: "text", nullable: true),
                    dispatch_office = table.Column<string>(type: "text", nullable: true),
                    destination_office = table.Column<string>(type: "text", nullable: true),
                    destination_type = table.Column<string>(type: "text", nullable: true),
                    guarantor_type = table.Column<string>(type: "text", nullable: true),
                    origin_type = table.Column<string>(type: "text", nullable: true),
                    transport_arrangement = table.Column<string>(type: "text", nullable: true),
                    transport_mode = table.Column<string>(type: "text", nullable: true),
                    transport_unit = table.Column<string>(type: "text", nullable: true),
                    journey_time = table.Column<string>(type: "text", nullable: true),
                    package_kind = table.Column<string>(type: "text", nullable: true),
                    invoice_number = table.Column<string>(type: "text", nullable: true),
                    excise_product_code = table.Column<string>(type: "text", nullable: true),
                    cn_code = table.Column<string>(type: "text", nullable: true),
                    goods = table.Column<string>(type: "text", nullable: false),
                    vehicle = table.Column<string>(type: "text", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    net_mass_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    gross_mass_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    density15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    dispatch_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    arc = table.Column<string>(type: "text", nullable: true),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    arrived_on = table.Column<DateOnly>(type: "date", nullable: true),
                    conclusion = table.Column<int>(type: "integer", nullable: false),
                    received = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    refused = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    reason_code = table.Column<string>(type: "text", nullable: true),
                    reason_text = table.Column<string>(type: "text", nullable: true),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    consignee = table.Column<string>(type: "jsonb", nullable: false),
                    consignor = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_emcs_drafts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "equipment_closures",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<string>(type: "text", nullable: false),
                    place_id = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<int>(type: "integer", nullable: false),
                    source_number = table.Column<string>(type: "text", nullable: false),
                    was_on = table.Column<bool>(type: "boolean", nullable: false),
                    closed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    released_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_equipment_closures", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "goods_conversions",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    source_tank_id = table.Column<int>(type: "integer", nullable: false),
                    source_material_id = table.Column<int>(type: "integer", nullable: false),
                    target_tank_id = table.Column<int>(type: "integer", nullable: false),
                    target_material_id = table.Column<int>(type: "integer", nullable: false),
                    owner_id = table.Column<int>(type: "integer", nullable: true),
                    quantity_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    test_id = table.Column<int>(type: "integer", nullable: true),
                    sample_required = table.Column<bool>(type: "boolean", nullable: false),
                    requested_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    requested_by = table.Column<string>(type: "text", nullable: true),
                    decided_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decision_note = table.Column<string>(type: "text", nullable: true),
                    transfer_ids = table.Column<List<int>>(type: "integer[]", nullable: false),
                    released_arm_ids = table.Column<List<int>>(type: "integer[]", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_goods_conversions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "goods_profiles",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    un_number = table.Column<string>(type: "text", nullable: true),
                    hazard_class = table.Column<string>(type: "text", nullable: true),
                    packing_group = table.Column<string>(type: "text", nullable: true),
                    min_temperature_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    max_temperature_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    heating_required = table.Column<bool>(type: "boolean", nullable: false),
                    nitrogen_required = table.Column<bool>(type: "boolean", nullable: false),
                    min_pressure_bar = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    max_pressure_bar = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    max_fill_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    price_per1000 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    downgrade_to_material_id = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_goods_profiles", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "legacy_movements",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    number = table.Column<string>(type: "text", nullable: false),
                    document = table.Column<string>(type: "text", nullable: true),
                    direction = table.Column<string>(type: "text", nullable: false),
                    product_id = table.Column<int>(type: "integer", nullable: true),
                    material_id = table.Column<int>(type: "integer", nullable: true),
                    quantity_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    imported_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_movements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "line_readings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    transaction_id = table.Column<int>(type: "integer", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    entered_by = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    parts = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_line_readings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_assets",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    target_id = table.Column<int>(type: "integer", nullable: true),
                    location = table.Column<string>(type: "text", nullable: true),
                    manufacturer = table.Column<string>(type: "text", nullable: true),
                    model = table.Column<string>(type: "text", nullable: true),
                    serial_number = table.Column<string>(type: "text", nullable: true),
                    installed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    affects = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_assets", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_plans",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    asset_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    every_days = table.Column<int>(type: "integer", nullable: false),
                    every_volume_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    every_loads = table.Column<int>(type: "integer", nullable: false),
                    warn_days = table.Column<int>(type: "integer", nullable: false),
                    needs_shutdown = table.Column<bool>(type: "boolean", nullable: false),
                    checklist = table.Column<List<string>>(type: "text[]", nullable: false),
                    last_done_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_plans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    hourly_rate = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    flow_drop_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    flow_loads = table.Column<int>(type: "integer", nullable: false),
                    interruptions = table.Column<int>(type: "integer", nullable: false),
                    balance_days = table.Column<int>(type: "integer", nullable: false),
                    repeated_faults = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "overfill_tests",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    done_on = table.Column<DateOnly>(type: "date", nullable: false),
                    done_by = table.Column<string>(type: "text", nullable: false),
                    result = table.Column<string>(type: "text", nullable: false),
                    next_due = table.Column<DateOnly>(type: "date", nullable: true),
                    device = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_overfill_tests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "planning_day_plans",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    computed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    tasks = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planning_day_plans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "planning_demand_days",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    vehicles = table.Column<int>(type: "integer", nullable: false),
                    external = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planning_demand_days", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "planning_forecast_days",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    actual_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    made = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planning_forecast_days", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "planning_runs",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    computed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planning_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "planning_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    horizon_days = table.Column<int>(type: "integer", nullable: false),
                    history_days = table.Column<int>(type: "integer", nullable: false),
                    recalculate_minutes = table.Column<int>(type: "integer", nullable: false),
                    safety_days = table.Column<int>(type: "integer", nullable: false),
                    cover_days = table.Column<int>(type: "integer", nullable: false),
                    service_minutes = table.Column<int>(type: "integer", nullable: false),
                    rail_hours = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    transfer_m3h = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    people_per_day = table.Column<int>(type: "integer", nullable: true),
                    vehicles_per_person = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planning_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "planning_supply_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    lead_days = table.Column<int>(type: "integer", nullable: true),
                    safety_stock_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    lot_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planning_supply_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "safety_acknowledgements",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    shipment_id = table.Column<int>(type: "integer", nullable: false),
                    driver_id = table.Column<int>(type: "integer", nullable: true),
                    safety_version = table.Column<int>(type: "integer", nullable: false),
                    text_hash = table.Column<string>(type: "text", nullable: false),
                    language = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_safety_acknowledgements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "setup_skips",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    key = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    by = table.Column<string>(type: "text", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setup_skips", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_approvals",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    action = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    target_id = table.Column<int>(type: "integer", nullable: true),
                    title = table.Column<string>(type: "text", nullable: false),
                    payload = table.Column<string>(type: "text", nullable: true),
                    permission = table.Column<string>(type: "text", nullable: false),
                    proposed_by_id = table.Column<int>(type: "integer", nullable: false),
                    proposed_by = table.Column<string>(type: "text", nullable: true),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    decided_by_id = table.Column<int>(type: "integer", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decided_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    changes = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_approvals", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_audit_seals",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    entry_id = table.Column<int>(type: "integer", nullable: false),
                    hash = table.Column<string>(type: "text", nullable: false),
                    sealed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_audit_seals", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_company_identities",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    issuer = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<int>(type: "integer", nullable: true),
                    email = table.Column<string>(type: "text", nullable: true),
                    name = table.Column<string>(type: "text", nullable: true),
                    groups = table.Column<List<string>>(type: "text[]", nullable: false),
                    first_seen_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_seen_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    linked_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    linked_by = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_company_identities", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_device_keys",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    hash = table.Column<string>(type: "text", nullable: false),
                    first_seen_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_device_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_reports",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    site = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    loads = table.Column<int>(type: "integer", nullable: false),
                    load_minutes = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    pump_minutes = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    load_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    interrupted = table.Column<int>(type: "integer", nullable: false),
                    waits = table.Column<int>(type: "integer", nullable: false),
                    wait_minutes = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    bays = table.Column<int>(type: "integer", nullable: false),
                    at_bays = table.Column<int>(type: "integer", nullable: false),
                    loss_days = table.Column<int>(type: "integer", nullable: false),
                    unmeasured_days = table.Column<int>(type: "integer", nullable: false),
                    loss_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    throughput_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    loss_cause = table.Column<string>(type: "text", nullable: true),
                    loss_cause_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    problems_now = table.Column<int>(type: "integer", nullable: false),
                    problems_today = table.Column<int>(type: "integer", nullable: false),
                    problems = table.Column<List<string>>(type: "text[]", nullable: false),
                    demo = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    goods = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_reports", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_reroutes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    order_id = table.Column<int>(type: "integer", nullable: false),
                    shipment_number = table.Column<string>(type: "text", nullable: false),
                    from_site = table.Column<string>(type: "text", nullable: false),
                    to_site = table.Column<string>(type: "text", nullable: true),
                    payload = table.Column<string>(type: "text", nullable: false),
                    reasons = table.Column<List<string>>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    cancel_order_id = table.Column<int>(type: "integer", nullable: true),
                    new_order_id = table.Column<int>(type: "integer", nullable: true),
                    result = table.Column<string>(type: "text", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_reroutes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_rules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    late_minutes = table.Column<int>(type: "integer", nullable: false),
                    max_queue = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_security_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    second_factor_roles = table.Column<List<int>>(type: "integer[]", nullable: false),
                    second_factor_portal = table.Column<bool>(type: "boolean", nullable: false),
                    approvals = table.Column<List<string>>(type: "text[]", nullable: false),
                    approval_hours = table.Column<int>(type: "integer", nullable: false),
                    inactive_days = table.Column<int>(type: "integer", nullable: false),
                    key_max_age_days = table.Column<int>(type: "integer", nullable: false),
                    local_restricted = table.Column<bool>(type: "boolean", nullable: false),
                    local_users = table.Column<List<int>>(type: "integer[]", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    groups = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_security_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sites_user_factors",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<int>(type: "integer", nullable: false),
                    secret = table.Column<string>(type: "text", nullable: true),
                    pending = table.Column<string>(type: "text", nullable: true),
                    pending_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    activated_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    stamp = table.Column<string>(type: "text", nullable: false),
                    last_step = table.Column<long>(type: "bigint", nullable: false),
                    failures = table.Column<int>(type: "integer", nullable: false),
                    locked_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    code_salt = table.Column<string>(type: "text", nullable: false),
                    codes = table.Column<List<string>>(type: "text[]", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites_user_factors", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "spare_parts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    code = table.Column<string>(type: "text", nullable: true),
                    unit = table.Column<string>(type: "text", nullable: false),
                    stock = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    minimum = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    shelf = table.Column<string>(type: "text", nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_spare_parts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tank_alarms",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    priority = table.Column<string>(type: "text", nullable: false),
                    raised_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    limit = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    cleared_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ack_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ack_by = table.Column<string>(type: "text", nullable: true),
                    ack_note = table.Column<string>(type: "text", nullable: true),
                    shelved_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    shelved_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    shelved_by = table.Column<string>(type: "text", nullable: true),
                    shelve_reason = table.Column<string>(type: "text", nullable: true),
                    repeats = table.Column<int>(type: "integer", nullable: false),
                    operation = table.Column<string>(type: "text", nullable: true),
                    operation_direction = table.Column<string>(type: "text", nullable: true),
                    sudden = table.Column<bool>(type: "boolean", nullable: false),
                    detail = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tank_alarms", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tank_changeovers",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    from_material_id = table.Column<int>(type: "integer", nullable: false),
                    to_material_id = table.Column<int>(type: "integer", nullable: false),
                    verdict = table.Column<string>(type: "text", nullable: true),
                    was_in_service = table.Column<bool>(type: "boolean", nullable: false),
                    certificate_number = table.Column<string>(type: "text", nullable: true),
                    certificate_by = table.Column<string>(type: "text", nullable: true),
                    certificate_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    started_by = table.Column<string>(type: "text", nullable: true),
                    finished_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    finished_by = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    steps = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tank_changeovers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tank_condition_readings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    pressure_bar = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    temperature_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    fill_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    nitrogen_on = table.Column<bool>(type: "boolean", nullable: true),
                    heating_on = table.Column<bool>(type: "boolean", nullable: true),
                    @operator = table.Column<string>(name: "operator", type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tank_condition_readings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tank_limits",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tank_id = table.Column<int>(type: "integer", nullable: false),
                    low_low_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    low_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    high_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    high_high_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    critical_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    critical_level_mm = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    temp_min_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    temp_max_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    max_rise_lph = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    max_fall_lph = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    hysteresis_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    delay_seconds = table.Column<int>(type: "integer", nullable: false),
                    idle_threshold_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tank_limits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tank_watch_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    sample_seconds = table.Column<int>(type: "integer", nullable: false),
                    stale_minutes = table.Column<int>(type: "integer", nullable: false),
                    flow_minutes = table.Column<int>(type: "integer", nullable: false),
                    min_flow_lph = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    idle_threshold_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    idle_hours = table.Column<int>(type: "integer", nullable: false),
                    settle_minutes = table.Column<int>(type: "integer", nullable: false),
                    frozen_minutes = table.Column<int>(type: "integer", nullable: false),
                    frozen_idle_hours = table.Column<int>(type: "integer", nullable: false),
                    max_shelve_hours = table.Column<int>(type: "integer", nullable: false),
                    flood_count = table.Column<int>(type: "integer", nullable: false),
                    flood_minutes = table.Column<int>(type: "integer", nullable: false),
                    remind_minutes = table.Column<int>(type: "integer", nullable: false),
                    notify_from = table.Column<string>(type: "text", nullable: false),
                    block_critical = table.Column<bool>(type: "boolean", nullable: false),
                    test_warn_days = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    priorities = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tank_watch_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tanker_load_limits",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    unit_id = table.Column<int>(type: "integer", nullable: false),
                    max_fill_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    no_fill_from_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    no_fill_to_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    load_temperature_c = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    front_position_m = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    rear_position_m = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    front_empty_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    rear_empty_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    front_max_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    rear_max_kg = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    positions = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tanker_load_limits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "training_runs",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    exercise = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<int>(type: "integer", nullable: false),
                    person = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    finished_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    score = table.Column<int>(type: "integer", nullable: false),
                    mistakes = table.Column<List<string>>(type: "text[]", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    steps = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unattended_alerts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    plan_id = table.Column<int>(type: "integer", nullable: false),
                    shipment_id = table.Column<int>(type: "integer", nullable: true),
                    code = table.Column<string>(type: "text", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    raised_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    escalated_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    taken_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    taken_by = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_unattended_alerts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unattended_plans",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    days = table.Column<int[]>(type: "integer[]", nullable: false),
                    start_minute = table.Column<int>(type: "integer", nullable: false),
                    end_minute = table.Column<int>(type: "integer", nullable: false),
                    stop_before_end_minutes = table.Column<int>(type: "integer", nullable: false),
                    product_ids = table.Column<List<int>>(type: "integer[]", nullable: false),
                    carrier_ids = table.Column<List<int>>(type: "integer[]", nullable: false),
                    max_quantity_l15 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    require_appointment = table.Column<bool>(type: "boolean", nullable: false),
                    require_pin = table.Column<bool>(type: "boolean", nullable: false),
                    require_safety = table.Column<bool>(type: "boolean", nullable: false),
                    require_truck_check = table.Column<bool>(type: "boolean", nullable: false),
                    duty_name = table.Column<string>(type: "text", nullable: false),
                    duty_phone = table.Column<string>(type: "text", nullable: false),
                    escalation_name = table.Column<string>(type: "text", nullable: true),
                    escalation_phone = table.Column<string>(type: "text", nullable: true),
                    escalate_after_minutes = table.Column<int>(type: "integer", nullable: false),
                    stuck_minutes = table.Column<int>(type: "integer", nullable: false),
                    stopped_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    stop_reason = table.Column<string>(type: "text", nullable: true),
                    crew_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_unattended_plans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vapour_factors",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    material_id = table.Column<int>(type: "integer", nullable: false),
                    loading_g_per_m3 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    receipt_g_per_m3 = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    standing_g_per_day = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    recovery_percent = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vapour_factors", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vapour_runs",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    unit = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    recovered_l = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    @operator = table.Column<string>(name: "operator", type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vapour_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "weakness_decisions",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    signal_key = table.Column<string>(type: "text", nullable: false),
                    accepted = table.Column<bool>(type: "boolean", nullable: false),
                    work_order_id = table.Column<int>(type: "integer", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    quiet_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_weakness_decisions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "work_orders",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    asset_id = table.Column<int>(type: "integer", nullable: false),
                    plan_id = table.Column<int>(type: "integer", nullable: true),
                    plan_due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    title = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    reported_by = table.Column<string>(type: "text", nullable: true),
                    reported_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    assigned_to = table.Column<string>(type: "text", nullable: true),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_by = table.Column<string>(type: "text", nullable: true),
                    out_of_service = table.Column<bool>(type: "boolean", nullable: false),
                    down_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    down_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    waiting_for = table.Column<string>(type: "text", nullable: true),
                    finding = table.Column<string>(type: "text", nullable: true),
                    other_cost = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    hourly_rate = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    signal_key = table.Column<string>(type: "text", nullable: true),
                    evidence = table.Column<List<string>>(type: "text[]", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    checks = table.Column<string>(type: "jsonb", nullable: true),
                    entries = table.Column<string>(type: "jsonb", nullable: true),
                    parts = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_orders", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "work_permit_types",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    measures = table.Column<List<string>>(type: "text[]", nullable: false),
                    gas_required = table.Column<bool>(type: "boolean", nullable: false),
                    gas_repeat_minutes = table.Column<int>(type: "integer", nullable: false),
                    isolation_required = table.Column<bool>(type: "boolean", nullable: false),
                    max_hours = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    gas_limits = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_permit_types", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "work_permits",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    number = table.Column<string>(type: "text", nullable: false),
                    type_id = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    work_order_id = table.Column<int>(type: "integer", nullable: true),
                    work = table.Column<string>(type: "text", nullable: false),
                    location = table.Column<string>(type: "text", nullable: false),
                    contractor = table.Column<string>(type: "text", nullable: true),
                    responsible = table.Column<string>(type: "text", nullable: true),
                    valid_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    valid_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    requested_by_user_id = table.Column<int>(type: "integer", nullable: true),
                    requested_by = table.Column<string>(type: "text", nullable: true),
                    requested_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    edited_by_user_id = table.Column<int>(type: "integer", nullable: true),
                    edited_by = table.Column<string>(type: "text", nullable: true),
                    approved_by_user_id = table.Column<int>(type: "integer", nullable: true),
                    approved_by = table.Column<string>(type: "text", nullable: true),
                    approved_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    conflict_note = table.Column<string>(type: "text", nullable: true),
                    started_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    events = table.Column<string>(type: "jsonb", nullable: true),
                    gas = table.Column<string>(type: "jsonb", nullable: true),
                    isolations = table.Column<string>(type: "jsonb", nullable: true),
                    measures = table.Column<string>(type: "jsonb", nullable: true),
                    places = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_permits", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_blend_formulas_material_id",
                table: "blend_formulas",
                column: "material_id");

            migrationBuilder.CreateIndex(
                name: "ix_blend_orders_tank_id_status",
                table: "blend_orders",
                columns: new[] { "tank_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_cargo_declarations_unit_id_compartment_no",
                table: "cargo_declarations",
                columns: new[] { "unit_id", "compartment_no" });

            migrationBuilder.CreateIndex(
                name: "ix_compatibility_rules_previous_material_id_next_material_id",
                table: "compatibility_rules",
                columns: new[] { "previous_material_id", "next_material_id" });

            migrationBuilder.CreateIndex(
                name: "ix_cutover_confirmations_key",
                table: "cutover_confirmations",
                column: "key");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_hazards_product_id",
                table: "delivery_hazards",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_messages_note_id",
                table: "delivery_messages",
                column: "note_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_messages_request_id",
                table: "delivery_messages",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_delivery_messages_status",
                table: "delivery_messages",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_notes_number",
                table: "delivery_notes",
                column: "number");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_notes_official_id",
                table: "delivery_notes",
                column: "official_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_notes_shipment_id",
                table: "delivery_notes",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_notes_status",
                table: "delivery_notes",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_parties_company_id",
                table: "delivery_parties",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_seals_code",
                table: "document_seals",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_seals_document_id",
                table: "document_seals",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_signatures_shipment_id",
                table: "document_signatures",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_driver_links_shipment_id",
                table: "driver_links",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_driver_links_token_hash",
                table: "driver_links",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_emcs_drafts_excise_document_id",
                table: "emcs_drafts",
                column: "excise_document_id");

            migrationBuilder.CreateIndex(
                name: "ix_equipment_closures_released_utc",
                table: "equipment_closures",
                column: "released_utc");

            migrationBuilder.CreateIndex(
                name: "ix_goods_conversions_target_tank_id_status",
                table: "goods_conversions",
                columns: new[] { "target_tank_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_goods_profiles_material_id",
                table: "goods_profiles",
                column: "material_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_legacy_movements_day",
                table: "legacy_movements",
                column: "day");

            migrationBuilder.CreateIndex(
                name: "ix_line_readings_transaction_id",
                table: "line_readings",
                column: "transaction_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_assets_kind_target_id",
                table: "maintenance_assets",
                columns: new[] { "kind", "target_id" });

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_plans_asset_id",
                table: "maintenance_plans",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_overfill_tests_tank_id",
                table: "overfill_tests",
                column: "tank_id");

            migrationBuilder.CreateIndex(
                name: "ix_planning_day_plans_day",
                table: "planning_day_plans",
                column: "day",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_planning_demand_days_day",
                table: "planning_demand_days",
                column: "day",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_planning_forecast_days_material_id_day",
                table: "planning_forecast_days",
                columns: new[] { "material_id", "day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_planning_supply_rules_material_id",
                table: "planning_supply_rules",
                column: "material_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_safety_acknowledgements_shipment_id",
                table: "safety_acknowledgements",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_setup_skips_key",
                table: "setup_skips",
                column: "key");

            migrationBuilder.CreateIndex(
                name: "ix_sites_approvals_status",
                table: "sites_approvals",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_sites_audit_seals_entry_id",
                table: "sites_audit_seals",
                column: "entry_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sites_company_identities_issuer_subject",
                table: "sites_company_identities",
                columns: new[] { "issuer", "subject" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sites_company_identities_user_id",
                table: "sites_company_identities",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_sites_reports_site",
                table: "sites_reports",
                column: "site",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sites_reroutes_status",
                table: "sites_reroutes",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_sites_user_factors_user_id",
                table: "sites_user_factors",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tank_alarms_raised_utc",
                table: "tank_alarms",
                column: "raised_utc");

            migrationBuilder.CreateIndex(
                name: "ix_tank_alarms_tank_id_cleared_utc",
                table: "tank_alarms",
                columns: new[] { "tank_id", "cleared_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_tank_changeovers_tank_id_status",
                table: "tank_changeovers",
                columns: new[] { "tank_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_tank_condition_readings_tank_id",
                table: "tank_condition_readings",
                column: "tank_id");

            migrationBuilder.CreateIndex(
                name: "ix_tank_limits_tank_id",
                table: "tank_limits",
                column: "tank_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tanker_load_limits_unit_id",
                table: "tanker_load_limits",
                column: "unit_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_status",
                table: "training_runs",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_user_id",
                table: "training_runs",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_unattended_alerts_shipment_id",
                table: "unattended_alerts",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_vapour_factors_material_id",
                table: "vapour_factors",
                column: "material_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vapour_runs_unit_from_utc",
                table: "vapour_runs",
                columns: new[] { "unit", "from_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_weakness_decisions_signal_key",
                table: "weakness_decisions",
                column: "signal_key");

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_asset_id",
                table: "work_orders",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_number",
                table: "work_orders",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_status",
                table: "work_orders",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_work_permits_number",
                table: "work_permits",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_permits_status",
                table: "work_permits",
                column: "status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "blend_formulas");

            migrationBuilder.DropTable(
                name: "blend_orders");

            migrationBuilder.DropTable(
                name: "blend_property_rules");

            migrationBuilder.DropTable(
                name: "blend_settings");

            migrationBuilder.DropTable(
                name: "cargo_declarations");

            migrationBuilder.DropTable(
                name: "cargo_mix_bans");

            migrationBuilder.DropTable(
                name: "compatibility_rules");

            migrationBuilder.DropTable(
                name: "cutover_confirmations");

            migrationBuilder.DropTable(
                name: "delivery_hazards");

            migrationBuilder.DropTable(
                name: "delivery_messages");

            migrationBuilder.DropTable(
                name: "delivery_note_settings");

            migrationBuilder.DropTable(
                name: "delivery_notes");

            migrationBuilder.DropTable(
                name: "delivery_parties");

            migrationBuilder.DropTable(
                name: "delivery_sync");

            migrationBuilder.DropTable(
                name: "document_seals");

            migrationBuilder.DropTable(
                name: "document_signatures");

            migrationBuilder.DropTable(
                name: "driver_app_settings");

            migrationBuilder.DropTable(
                name: "driver_links");

            migrationBuilder.DropTable(
                name: "emcs_drafts");

            migrationBuilder.DropTable(
                name: "equipment_closures");

            migrationBuilder.DropTable(
                name: "goods_conversions");

            migrationBuilder.DropTable(
                name: "goods_profiles");

            migrationBuilder.DropTable(
                name: "legacy_movements");

            migrationBuilder.DropTable(
                name: "line_readings");

            migrationBuilder.DropTable(
                name: "maintenance_assets");

            migrationBuilder.DropTable(
                name: "maintenance_plans");

            migrationBuilder.DropTable(
                name: "maintenance_settings");

            migrationBuilder.DropTable(
                name: "overfill_tests");

            migrationBuilder.DropTable(
                name: "planning_day_plans");

            migrationBuilder.DropTable(
                name: "planning_demand_days");

            migrationBuilder.DropTable(
                name: "planning_forecast_days");

            migrationBuilder.DropTable(
                name: "planning_runs");

            migrationBuilder.DropTable(
                name: "planning_settings");

            migrationBuilder.DropTable(
                name: "planning_supply_rules");

            migrationBuilder.DropTable(
                name: "safety_acknowledgements");

            migrationBuilder.DropTable(
                name: "setup_skips");

            migrationBuilder.DropTable(
                name: "sites_approvals");

            migrationBuilder.DropTable(
                name: "sites_audit_seals");

            migrationBuilder.DropTable(
                name: "sites_company_identities");

            migrationBuilder.DropTable(
                name: "sites_device_keys");

            migrationBuilder.DropTable(
                name: "sites_reports");

            migrationBuilder.DropTable(
                name: "sites_reroutes");

            migrationBuilder.DropTable(
                name: "sites_rules");

            migrationBuilder.DropTable(
                name: "sites_security_settings");

            migrationBuilder.DropTable(
                name: "sites_user_factors");

            migrationBuilder.DropTable(
                name: "spare_parts");

            migrationBuilder.DropTable(
                name: "tank_alarms");

            migrationBuilder.DropTable(
                name: "tank_changeovers");

            migrationBuilder.DropTable(
                name: "tank_condition_readings");

            migrationBuilder.DropTable(
                name: "tank_limits");

            migrationBuilder.DropTable(
                name: "tank_watch_settings");

            migrationBuilder.DropTable(
                name: "tanker_load_limits");

            migrationBuilder.DropTable(
                name: "training_runs");

            migrationBuilder.DropTable(
                name: "unattended_alerts");

            migrationBuilder.DropTable(
                name: "unattended_plans");

            migrationBuilder.DropTable(
                name: "vapour_factors");

            migrationBuilder.DropTable(
                name: "vapour_runs");

            migrationBuilder.DropTable(
                name: "weakness_decisions");

            migrationBuilder.DropTable(
                name: "work_orders");

            migrationBuilder.DropTable(
                name: "work_permit_types");

            migrationBuilder.DropTable(
                name: "work_permits");
        }
    }
}
