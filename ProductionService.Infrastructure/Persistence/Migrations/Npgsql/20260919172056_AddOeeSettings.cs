using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductionService.Infrastructure.Persistence.Migrations.Npgsql
{
    /// <inheritdoc />
    public partial class AddOeeSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "oee_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    station_id = table.Column<Guid>(type: "uuid", nullable: true),
                    oee_target = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: true),
                    minor_stop_threshold_sec = table.Column<int>(type: "integer", nullable: false, defaultValue: 120),
                    downtime_alert_after_min = table.Column<int>(type: "integer", nullable: true),
                    unassigned_reason_alert_after_min = table.Column<int>(type: "integer", nullable: true),
                    finalize_after_hours = table.Column<int>(type: "integer", nullable: false, defaultValue: 24),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_oee_settings", x => x.id);
                    table.CheckConstraint("ck_oee_settings_target", "\"oee_target\" IS NULL OR (\"oee_target\" >= 0 AND \"oee_target\" <= 1)");
                    table.CheckConstraint("ck_oee_settings_thresholds", "\"minor_stop_threshold_sec\" >= 0 AND \"finalize_after_hours\" >= 1 AND (\"downtime_alert_after_min\" IS NULL OR \"downtime_alert_after_min\" > 0) AND (\"unassigned_reason_alert_after_min\" IS NULL OR \"unassigned_reason_alert_after_min\" > 0)");
                });

            migrationBuilder.CreateIndex(
                name: "ux_oee_settings_station",
                table: "oee_settings",
                column: "station_id",
                unique: true,
                filter: "\"station_id\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "oee_settings");
        }
    }
}
