using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductionService.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddWorkOrderExecution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "actual_start_utc",
                table: "production_orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "created_by_user_id",
                table: "production_orders",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "good_qty",
                table: "production_orders",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "held_at_utc",
                table: "production_orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hold_reason",
                table: "production_orders",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "planned_start_utc",
                table: "production_orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "priority",
                table: "production_orders",
                type: "int",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<string>(
                name: "released_by_user_id",
                table: "production_orders",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "rework_qty",
                table: "production_orders",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "scrap_qty",
                table: "production_orders",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "status_before_hold",
                table: "production_orders",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "idempotency_keys",
                columns: table => new
                {
                    key = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    endpoint = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    response_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_idempotency_keys", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "production_order_operations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    routing_step_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    step_no = table.Column<int>(type: "int", nullable: false),
                    operation_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    station_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    planned_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    good_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    scrap_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    rework_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    actual_start_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    actual_end_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_order_operations", x => x.id);
                    table.CheckConstraint("ck_production_order_operations_end", "[actual_end_utc] IS NULL OR [actual_start_utc] IS NULL OR [actual_end_utc] >= [actual_start_utc]");
                    table.CheckConstraint("ck_production_order_operations_planned_qty", "[planned_qty] > 0");
                    table.ForeignKey(
                        name: "FK_production_order_operations_production_orders_production_order_id",
                        column: x => x.production_order_id,
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "production_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    operation_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    station_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    shift_config_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    shift_date = table.Column<DateOnly>(type: "date", nullable: true),
                    good_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    scrap_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    rework_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    lot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    source = table.Column<int>(type: "int", nullable: false),
                    reported_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    reported_by_user_id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    is_voided = table.Column<bool>(type: "bit", nullable: false),
                    void_reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_reports", x => x.id);
                    table.CheckConstraint("ck_production_reports_qty", "[good_qty] >= 0 AND [scrap_qty] >= 0 AND [rework_qty] >= 0 AND [good_qty] + [scrap_qty] + [rework_qty] > 0");
                    table.ForeignKey(
                        name: "FK_production_reports_production_order_operations_operation_id",
                        column: x => x.operation_id,
                        principalTable: "production_order_operations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_production_reports_production_orders_production_order_id",
                        column: x => x.production_order_id,
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_report_defects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    production_report_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    defect_code_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_report_defects", x => x.id);
                    table.CheckConstraint("ck_production_report_defects_qty", "[qty] > 0");
                    table.ForeignKey(
                        name: "FK_production_report_defects_production_reports_production_report_id",
                        column: x => x.production_report_id,
                        principalTable: "production_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_priority",
                table: "production_orders",
                column: "priority");

            migrationBuilder.AddCheckConstraint(
                name: "ck_production_orders_priority",
                table: "production_orders",
                sql: "[priority] BETWEEN 1 AND 5");

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_keys_created",
                table: "idempotency_keys",
                column: "created_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_production_order_operations_station",
                table: "production_order_operations",
                column: "station_id");

            migrationBuilder.CreateIndex(
                name: "ux_production_order_operations_order_step",
                table: "production_order_operations",
                columns: new[] { "production_order_id", "step_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_report_defects_code",
                table: "production_report_defects",
                column: "defect_code_id");

            migrationBuilder.CreateIndex(
                name: "IX_production_report_defects_production_report_id",
                table: "production_report_defects",
                column: "production_report_id");

            migrationBuilder.CreateIndex(
                name: "IX_production_reports_operation_id",
                table: "production_reports",
                column: "operation_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_reports_order",
                table: "production_reports",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_reports_station_time",
                table: "production_reports",
                columns: new[] { "station_id", "reported_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "idempotency_keys");

            migrationBuilder.DropTable(
                name: "production_report_defects");

            migrationBuilder.DropTable(
                name: "production_reports");

            migrationBuilder.DropTable(
                name: "production_order_operations");

            migrationBuilder.DropIndex(
                name: "ix_production_orders_priority",
                table: "production_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_production_orders_priority",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "actual_start_utc",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "created_by_user_id",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "good_qty",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "held_at_utc",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "hold_reason",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "planned_start_utc",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "priority",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "released_by_user_id",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "rework_qty",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "scrap_qty",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "status_before_hold",
                table: "production_orders");
        }
    }
}
