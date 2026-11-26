using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductionService.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddEquipmentStateEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "equipment_state_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    station_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    state = table.Column<int>(type: "int", nullable: false),
                    started_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ended_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    loss_reason_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    source = table.Column<int>(type: "int", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    reason_assigned_by_user_id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    reason_assigned_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    source_message_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_state_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_equipment_state_events_production_orders_production_order_id",
                        column: x => x.production_order_id,
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "processed_messages",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    processed_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_processed_messages", x => x.message_id);
                });

            migrationBuilder.CreateTable(
                name: "production_counts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    station_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    bucket_start_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    total_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    reject_qty = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    source = table.Column<int>(type: "int", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_counts", x => x.id);
                    table.CheckConstraint("ck_production_counts_qty", "[total_qty] >= 0 AND [reject_qty] >= 0 AND [reject_qty] <= [total_qty]");
                    table.ForeignKey(
                        name: "FK_production_counts_production_orders_production_order_id",
                        column: x => x.production_order_id,
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_equipment_state_events_production_order_id",
                table: "equipment_state_events",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_equipment_state_events_station_start",
                table: "equipment_state_events",
                columns: new[] { "station_id", "started_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_equipment_state_events_message",
                table: "equipment_state_events",
                column: "source_message_id",
                unique: true,
                filter: "[source_message_id] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_state_events_open",
                table: "equipment_state_events",
                column: "station_id",
                unique: true,
                filter: "[ended_at_utc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_production_counts_production_order_id",
                table: "production_counts",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ux_production_counts_station_bucket_source",
                table: "production_counts",
                columns: new[] { "station_id", "bucket_start_utc", "source" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "equipment_state_events");

            migrationBuilder.DropTable(
                name: "processed_messages");

            migrationBuilder.DropTable(
                name: "production_counts");
        }
    }
}
