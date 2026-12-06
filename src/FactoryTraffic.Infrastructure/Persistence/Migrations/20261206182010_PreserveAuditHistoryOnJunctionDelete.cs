using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FactoryTraffic.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PreserveAuditHistoryOnJunctionDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuditEntries_Junctions_JunctionId",
                table: "AuditEntries");

            migrationBuilder.AddForeignKey(
                name: "FK_AuditEntries_Junctions_JunctionId",
                table: "AuditEntries",
                column: "JunctionId",
                principalTable: "Junctions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuditEntries_Junctions_JunctionId",
                table: "AuditEntries");

            migrationBuilder.AddForeignKey(
                name: "FK_AuditEntries_Junctions_JunctionId",
                table: "AuditEntries",
                column: "JunctionId",
                principalTable: "Junctions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
