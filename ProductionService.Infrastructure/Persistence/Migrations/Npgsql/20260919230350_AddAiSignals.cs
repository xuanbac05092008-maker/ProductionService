using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductionService.Infrastructure.Persistence.Migrations.Npgsql
{
    /// <inheritdoc />
    public partial class AddAiSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_signals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    detector_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    station_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject_kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    subject_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    subject_label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    detected_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_from_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_to_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    explanation = table.Column<string>(type: "text", nullable: false),
                    evidence = table.Column<string>(type: "jsonb", nullable: false, defaultValue: "{}"),
                    confidence = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: false),
                    recommendation = table.Column<string>(type: "text", nullable: true),
                    predicted_value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    predicted_unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    state = table.Column<int>(type: "integer", nullable: false),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    maintenance_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    maintenance_order_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_signals", x => x.id);
                    table.CheckConstraint("ck_ai_signals_confidence", "\"confidence\" >= 0 AND \"confidence\" <= 1");
                    table.CheckConstraint("ck_ai_signals_explanation", "LENGTH(\"explanation\") > 20");
                });

            migrationBuilder.CreateTable(
                name: "ai_signal_feedback",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    signal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    verdict = table.Column<int>(type: "integer", nullable: false),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    synced_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_signal_feedback", x => x.id);
                    table.ForeignKey(
                        name: "FK_ai_signal_feedback_ai_signals_signal_id",
                        column: x => x.signal_id,
                        principalTable: "ai_signals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_signal_feedback_synced",
                table: "ai_signal_feedback",
                column: "synced_at_utc");

            migrationBuilder.CreateIndex(
                name: "ux_ai_signal_feedback_user",
                table: "ai_signal_feedback",
                columns: new[] { "signal_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ai_signals_state",
                table: "ai_signals",
                column: "state");

            migrationBuilder.CreateIndex(
                name: "ix_ai_signals_station_time",
                table: "ai_signals",
                columns: new[] { "station_id", "detected_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_signal_feedback");

            migrationBuilder.DropTable(
                name: "ai_signals");
        }
    }
}
