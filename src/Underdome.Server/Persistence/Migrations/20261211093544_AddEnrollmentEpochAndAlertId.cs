using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Underdome.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEnrollmentEpochAndAlertId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SessionEvents_StationId_AgentSequence",
                table: "SessionEvents");

            migrationBuilder.DropIndex(
                name: "IX_Alerts_StationId",
                table: "Alerts");

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentEpoch",
                table: "Stations",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentEpoch",
                table: "SessionEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "AgentAlertId",
                table: "Alerts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SessionEvents_StationId_AgentSequence",
                table: "SessionEvents",
                columns: new[] { "StationId", "EnrollmentEpoch", "AgentSequence" },
                unique: true,
                filter: "\"AgentSequence\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_StationId_AgentAlertId",
                table: "Alerts",
                columns: new[] { "StationId", "AgentAlertId" },
                unique: true,
                filter: "\"AgentAlertId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SessionEvents_StationId_AgentSequence",
                table: "SessionEvents");

            migrationBuilder.DropIndex(
                name: "IX_Alerts_StationId_AgentAlertId",
                table: "Alerts");

            migrationBuilder.DropColumn(
                name: "EnrollmentEpoch",
                table: "Stations");

            migrationBuilder.DropColumn(
                name: "EnrollmentEpoch",
                table: "SessionEvents");

            migrationBuilder.DropColumn(
                name: "AgentAlertId",
                table: "Alerts");

            migrationBuilder.CreateIndex(
                name: "IX_SessionEvents_StationId_AgentSequence",
                table: "SessionEvents",
                columns: new[] { "StationId", "AgentSequence" },
                unique: true,
                filter: "\"AgentSequence\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_StationId",
                table: "Alerts",
                column: "StationId");
        }
    }
}
