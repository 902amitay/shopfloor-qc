using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ShopFloorQc.Storage.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AlertAcknowledge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "alerts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    violation_id = table.Column<long>(type: "bigint", nullable: false),
                    device = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    characteristic = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    rule = table.Column<short>(type: "smallint", nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<double>(type: "double precision", nullable: false),
                    raised_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    acknowledged_by = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_alerts", x => x.id);
                    table.CheckConstraint("ck_alerts_rule", "rule BETWEEN 1 AND 4");
                    table.CheckConstraint("ck_alerts_severity", "severity IN ('High', 'Medium')");
                    table.CheckConstraint("ck_alerts_state", "state IN ('Open', 'Acknowledged')");
                    table.ForeignKey(
                        name: "FK_alerts_violations_violation_id",
                        column: x => x.violation_id,
                        principalTable: "violations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_alerts_state_raised_at",
                table: "alerts",
                columns: new[] { "state", "raised_at" });

            migrationBuilder.CreateIndex(
                name: "ix_alerts_violation_id",
                table: "alerts",
                column: "violation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_alerts_raised_at_id",
                table: "alerts",
                columns: new[] { "raised_at", "id" },
                descending: new[] { true, true });

            migrationBuilder.CreateIndex(
                name: "ix_alerts_device_raised_at",
                table: "alerts",
                columns: new[] { "device", "raised_at" });

            // One-off backfill: an open alert for every existing violation. Rule 1 is High; rules 2-4 are Medium (#10).
            migrationBuilder.Sql(
                """
                INSERT INTO alerts (violation_id, device, characteristic, rule, severity, value, raised_at, state)
                SELECT id, device, characteristic, rule,
                       CASE rule WHEN 1 THEN 'High' ELSE 'Medium' END,
                       value, ts, 'Open'
                FROM violations v
                WHERE NOT EXISTS (SELECT 1 FROM alerts a WHERE a.violation_id = v.id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "alerts");
        }
    }
}
