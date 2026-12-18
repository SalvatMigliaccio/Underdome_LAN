using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Underdome.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCommandDeliveredAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DeliveredAt",
                table: "Commands",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeliveredAt",
                table: "Commands");
        }
    }
}
