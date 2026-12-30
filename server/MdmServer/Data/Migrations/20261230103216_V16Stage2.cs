using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MdmServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class V16Stage2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TheftProtectedSim",
                table: "Devices",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TheftProtectedSim",
                table: "Devices");
        }
    }
}
