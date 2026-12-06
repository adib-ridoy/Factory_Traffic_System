using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FactoryTraffic.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Junctions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Junctions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditEntries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    EventType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    DetailsJson = table.Column<string>(type: "jsonb", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditEntries_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ControllerCommands",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    CommandType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DesiredSignalsJson = table.Column<string>(type: "jsonb", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeadlineAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResponseDetails = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControllerCommands", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ControllerCommands_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ControllerStates",
                columns: table => new
                {
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ActualSignalsJson = table.Column<string>(type: "jsonb", nullable: false),
                    LastAcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControllerStates", x => x.JunctionId);
                    table.ForeignKey(
                        name: "FK_ControllerStates_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "JunctionStates",
                columns: table => new
                {
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    Mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CurrentPhase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DesiredSignalsJson = table.Column<string>(type: "jsonb", nullable: false),
                    ActualSignalsJson = table.Column<string>(type: "jsonb", nullable: false),
                    ControllerStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TransitionDeadlineAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JunctionStates", x => x.JunctionId);
                    table.ForeignKey(
                        name: "FK_JunctionStates_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Queues",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    Direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VehicleType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    QueueCount = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Queues", x => x.Id);
                    table.CheckConstraint("CK_Queues_QueueCount_NonNegative", "\"QueueCount\" >= 0");
                    table.ForeignKey(
                        name: "FK_Queues_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TelemetryEvents",
                columns: table => new
                {
                    EventId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    VehicleId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EventType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    VehicleType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SequenceNo = table.Column<long>(type: "bigint", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelemetryEvents", x => x.EventId);
                    table.ForeignKey(
                        name: "FK_TelemetryEvents_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VehicleSequenceCursors",
                columns: table => new
                {
                    JunctionId = table.Column<string>(type: "character varying(100)", nullable: false),
                    VehicleId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    LastSequenceNo = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehicleSequenceCursors", x => new { x.JunctionId, x.VehicleId });
                    table.ForeignKey(
                        name: "FK_VehicleSequenceCursors_Junctions_JunctionId",
                        column: x => x.JunctionId,
                        principalTable: "Junctions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_JunctionId_EventType_OccurredAt",
                table: "AuditEntries",
                columns: new[] { "JunctionId", "EventType", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_JunctionId_OccurredAt",
                table: "AuditEntries",
                columns: new[] { "JunctionId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ControllerCommands_JunctionId_Status_IssuedAt",
                table: "ControllerCommands",
                columns: new[] { "JunctionId", "Status", "IssuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Queues_JunctionId_Direction_VehicleType",
                table: "Queues",
                columns: new[] { "JunctionId", "Direction", "VehicleType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelemetryEvents_JunctionId_VehicleId_SequenceNo",
                table: "TelemetryEvents",
                columns: new[] { "JunctionId", "VehicleId", "SequenceNo" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEntries");

            migrationBuilder.DropTable(
                name: "ControllerCommands");

            migrationBuilder.DropTable(
                name: "ControllerStates");

            migrationBuilder.DropTable(
                name: "JunctionStates");

            migrationBuilder.DropTable(
                name: "Queues");

            migrationBuilder.DropTable(
                name: "TelemetryEvents");

            migrationBuilder.DropTable(
                name: "VehicleSequenceCursors");

            migrationBuilder.DropTable(
                name: "Junctions");
        }
    }
}
