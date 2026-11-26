using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductionService.Infrastructure.Persistence.Migrations.Npgsql
{
    /// <inheritdoc />
    public partial class MoveMaintenanceToProduction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "equipment_assets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    station_id = table.Column<Guid>(type: "uuid", nullable: true),
                    equipment_class_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    manufacturer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    serial_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    received_date_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    commissioned_on = table.Column<DateOnly>(type: "date", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false),
                    url_image = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    attributes = table.Column<string>(type: "jsonb", nullable: false, defaultValue: "{}"),
                    remarks = table.Column<string>(type: "text", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    created_by_user_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_assets", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "equipment_asset_history",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    change_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    changed_by_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    changed_by_user_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_asset_history", x => x.id);
                    table.ForeignKey(
                        name: "FK_equipment_asset_history_equipment_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "equipment_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    trigger_type = table.Column<int>(type: "integer", nullable: false),
                    interval_days = table.Column<int>(type: "integer", nullable: true),
                    interval_run_hours = table.Column<int>(type: "integer", nullable: true),
                    lead_days = table.Column<int>(type: "integer", nullable: false),
                    checklist_json = table.Column<string>(type: "jsonb", nullable: true),
                    last_done_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_due_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_maintenance_plans", x => x.id);
                    table.CheckConstraint("ck_maintenance_plans_interval", "(\"interval_days\" IS NULL OR \"interval_days\" > 0) AND (\"interval_run_hours\" IS NULL OR \"interval_run_hours\" > 0) AND \"lead_days\" >= 0");
                    table.ForeignKey(
                        name: "FK_maintenance_plans_equipment_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "equipment_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    station_id_snapshot = table.Column<Guid>(type: "uuid", nullable: true),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    type = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false, defaultValue: 3),
                    due_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requested_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    requested_by_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    assigned_to_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    findings = table.Column<string>(type: "text", nullable: true),
                    action_taken = table.Column<string>(type: "text", nullable: true),
                    checklist_result_json = table.Column<string>(type: "jsonb", nullable: true),
                    state_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ai_signal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_maintenance_orders", x => x.id);
                    table.CheckConstraint("ck_maintenance_orders_priority", "\"priority\" BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_maintenance_orders_equipment_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "equipment_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_maintenance_orders_maintenance_plans_plan_id",
                        column: x => x.plan_id,
                        principalTable: "maintenance_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_equipment_asset_history_asset",
                table: "equipment_asset_history",
                columns: new[] { "asset_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_equipment_assets_station",
                table: "equipment_assets",
                column: "station_id");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_assets_code",
                table: "equipment_assets",
                column: "asset_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_orders_asset",
                table: "maintenance_orders",
                columns: new[] { "asset_id", "requested_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_orders_plan_id",
                table: "maintenance_orders",
                column: "plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_orders_status",
                table: "maintenance_orders",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ux_maintenance_orders_no",
                table: "maintenance_orders",
                column: "order_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_plans_asset_id",
                table: "maintenance_plans",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_plans_due",
                table: "maintenance_plans",
                columns: new[] { "is_active", "next_due_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_maintenance_plans_code",
                table: "maintenance_plans",
                column: "code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "equipment_asset_history");

            migrationBuilder.DropTable(
                name: "maintenance_orders");

            migrationBuilder.DropTable(
                name: "maintenance_plans");

            migrationBuilder.DropTable(
                name: "equipment_assets");
        }
    }
}
