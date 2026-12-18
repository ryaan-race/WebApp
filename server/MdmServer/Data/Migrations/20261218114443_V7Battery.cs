using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MdmServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class V7Battery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BatteryHealth",
                table: "Devices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "BatteryTemperatureC",
                table: "Devices",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BatteryVoltageMv",
                table: "Devices",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BatterySamples",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: true),
                    Charging = table.Column<bool>(type: "INTEGER", nullable: true),
                    TemperatureC = table.Column<double>(type: "REAL", nullable: true),
                    VoltageMv = table.Column<int>(type: "INTEGER", nullable: true),
                    Health = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BatterySamples", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BatterySamples_DeviceId_At",
                table: "BatterySamples",
                columns: new[] { "DeviceId", "At" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BatterySamples");

            migrationBuilder.DropColumn(
                name: "BatteryHealth",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "BatteryTemperatureC",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "BatteryVoltageMv",
                table: "Devices");
        }
    }
}
