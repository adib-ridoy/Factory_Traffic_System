using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FactoryTraffic.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackQueueWaitStartTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OldestVehicleWaitingSince",
                table: "Queues",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE "Queues"
                SET "OldestVehicleWaitingSince" = "UpdatedAt"
                WHERE "QueueCount" > 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OldestVehicleWaitingSince",
                table: "Queues");
        }
    }
}
