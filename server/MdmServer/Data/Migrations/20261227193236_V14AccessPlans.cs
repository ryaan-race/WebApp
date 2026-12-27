using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MdmServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class V14AccessPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AccessPlanId",
                table: "Users",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AllowPermissions",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BlockPermissions",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Disabled",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AccessPlans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    Permissions = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccessPlans", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccessPlans_Name",
                table: "AccessPlans",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccessPlans");

            migrationBuilder.DropColumn(
                name: "AccessPlanId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AllowPermissions",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "BlockPermissions",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Disabled",
                table: "Users");
        }
    }
}
