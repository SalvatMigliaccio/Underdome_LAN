using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Underdome.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStationPendingShutdown : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PendingShutdownAfterCleanup",
                table: "Stations",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PendingShutdownAfterCleanup",
                table: "Stations");
        }
    }
}
