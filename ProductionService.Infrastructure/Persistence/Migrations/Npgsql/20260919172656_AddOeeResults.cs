using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductionService.Infrastructure.Persistence.Migrations.Npgsql
{
    /// <inheritdoc />
    public partial class AddOeeResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "oee_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    station_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shift_config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shift_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    shift_date = table.Column<DateOnly>(type: "date", nullable: false),
                    period_start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    period_end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    pot_sec = table.Column<int>(type: "integer", nullable: false),
                    pdot_sec = table.Column<int>(type: "integer", nullable: false),
                    pbt_sec = table.Column<int>(type: "integer", nullable: false),
                    adot_sec = table.Column<int>(type: "integer", nullable: false),
                    aust_sec = table.Column<int>(type: "integer", nullable: false),
                    apt_sec = table.Column<int>(type: "integer", nullable: false),
                    pri_qty_sec = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    produced_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    good_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    scrap_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    rework_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    availability = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    effectiveness = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    quality_ratio = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    oee = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    effectiveness_over_100 = table.Column<bool>(type: "boolean", nullable: false),
                    missing_pri_qty = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    data_coverage = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: false),
                    is_final = table.Column<bool>(type: "boolean", nullable: false),
                    calc_version = table.Column<int>(type: "integer", nullable: false),
                    calculated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_oee_results", x => x.id);
                    table.CheckConstraint("ck_oee_results_time", "\"pot_sec\" >= 0 AND \"pdot_sec\" >= 0 AND \"pbt_sec\" >= 0 AND \"adot_sec\" >= 0 AND \"aust_sec\" >= 0 AND \"apt_sec\" >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_oee_results_period_start",
                table: "oee_results",
                column: "period_start_utc");

            migrationBuilder.CreateIndex(
                name: "ux_oee_results_station_shift",
                table: "oee_results",
                columns: new[] { "station_id", "shift_date", "shift_config_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "oee_results");
        }
    }
}
