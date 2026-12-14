using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Underdome.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPanelSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PanelSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OperatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LastSeenAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PanelSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PanelSessions_Operators_OperatorId",
                        column: x => x.OperatorId,
                        principalTable: "Operators",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PanelSessions_LastSeenAt",
                table: "PanelSessions",
                column: "LastSeenAt");

            migrationBuilder.CreateIndex(
                name: "IX_PanelSessions_OperatorId",
                table: "PanelSessions",
                column: "OperatorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PanelSessions");
        }
    }
}
