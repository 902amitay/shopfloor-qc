using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ShopFloorQc.Storage.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "device_status",
                columns: table => new
                {
                    device = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    last_success = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_fresh_update = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_status", x => x.device);
                });

            migrationBuilder.CreateTable(
                name: "measurements",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    device = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    characteristic = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    value = table.Column<double>(type: "double precision", nullable: false),
                    ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_measurements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "spc_limits",
                columns: table => new
                {
                    device = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    characteristic = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    center = table.Column<double>(type: "double precision", nullable: false),
                    sigma = table.Column<double>(type: "double precision", nullable: false),
                    ucl = table.Column<double>(type: "double precision", nullable: false),
                    lcl = table.Column<double>(type: "double precision", nullable: false),
                    mr_ucl = table.Column<double>(type: "double precision", nullable: false),
                    baseline_size = table.Column<int>(type: "integer", nullable: false),
                    established_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_spc_limits", x => new { x.device, x.characteristic });
                    table.CheckConstraint("ck_spc_limits_sigma", "sigma > 0");
                });

            migrationBuilder.CreateTable(
                name: "violations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    device = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    characteristic = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    rule = table.Column<short>(type: "smallint", nullable: false),
                    value = table.Column<double>(type: "double precision", nullable: false),
                    ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_violations", x => x.id);
                    table.CheckConstraint("ck_violations_rule", "rule BETWEEN 1 AND 4");
                });

            migrationBuilder.CreateIndex(
                name: "ix_measurements_device_characteristic_ts",
                table: "measurements",
                columns: new[] { "device", "characteristic", "ts" });

            migrationBuilder.CreateIndex(
                name: "ix_violations_device_characteristic_ts",
                table: "violations",
                columns: new[] { "device", "characteristic", "ts" });

            migrationBuilder.CreateIndex(
                name: "ix_violations_ts",
                table: "violations",
                column: "ts");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_status");

            migrationBuilder.DropTable(
                name: "measurements");

            migrationBuilder.DropTable(
                name: "spc_limits");

            migrationBuilder.DropTable(
                name: "violations");
        }
    }
}
