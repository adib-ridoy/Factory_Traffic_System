using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FactoryTraffic.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddControllerSimulationState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ManualOverrideExpiresAt",
                table: "JunctionStates",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PendingControllerCommandId",
                table: "JunctionStates",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ManualOverrideExpiresAt",
                table: "JunctionStates");

            migrationBuilder.DropColumn(
                name: "PendingControllerCommandId",
                table: "JunctionStates");
        }
    }
}
