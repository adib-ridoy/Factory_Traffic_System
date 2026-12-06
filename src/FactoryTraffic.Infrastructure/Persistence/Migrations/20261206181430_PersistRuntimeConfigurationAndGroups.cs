using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FactoryTraffic.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersistRuntimeConfigurationAndGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActiveMovementGroupId",
                table: "JunctionStates",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingMovementGroupId",
                table: "JunctionStates",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ConfigurationJson",
                table: "Junctions",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ActiveMovementGroupId",
                table: "JunctionStates");

            migrationBuilder.DropColumn(
                name: "PendingMovementGroupId",
                table: "JunctionStates");

            migrationBuilder.DropColumn(
                name: "ConfigurationJson",
                table: "Junctions");
        }
    }
}
