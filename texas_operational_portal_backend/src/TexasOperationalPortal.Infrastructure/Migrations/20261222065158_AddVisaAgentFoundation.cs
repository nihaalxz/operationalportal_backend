using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasOperationalPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVisaAgentFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "visa_agent_runs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "Running"),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DurationMs = table.Column<long>(type: "bigint", nullable: true),
                    ProcessedCount = table.Column<int>(type: "int", nullable: false),
                    SuccessfulCount = table.Column<int>(type: "int", nullable: false),
                    FailedCount = table.Column<int>(type: "int", nullable: false),
                    ErrorSummary = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    TriggeredByUserId = table.Column<long>(type: "bigint", nullable: true),
                    CorrelationId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visa_agent_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "visa_agent_sources",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    MailboxAccountId = table.Column<long>(type: "bigint", nullable: true),
                    ExternalMessageId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    ExternalAttachmentId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    ContentHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DedupKey = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ProcessingStatus = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "Received"),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ProcessedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    ErrorSummary = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visa_agent_sources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "visa_monitoring_states",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ServiceType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false, defaultValue: "Visa"),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    ApplicantId = table.Column<long>(type: "bigint", nullable: true),
                    GovernmentStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    GovernmentStatusSource = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    LastSuccessfulCheckAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NextCheckAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    MonitoringEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    RequiresManualReview = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visa_monitoring_states", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "visa_agent_actions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    ServiceType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false, defaultValue: "Visa"),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    ApplicantId = table.Column<long>(type: "bigint", nullable: true),
                    ActionType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ProposedValue = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PreviousValue = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ConfidenceScore = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    SourceId = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "Pending"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReviewedByUserId = table.Column<long>(type: "bigint", nullable: true),
                    ReviewRemarks = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visa_agent_actions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_visa_agent_actions_visa_agent_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "visa_agent_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_visa_agent_actions_visa_agent_sources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "visa_agent_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "visa_status_history",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ServiceType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false, defaultValue: "Visa"),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    ApplicantId = table.Column<long>(type: "bigint", nullable: true),
                    PreviousStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    NewStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SourceType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SourceId = table.Column<long>(type: "bigint", nullable: true),
                    VerificationStatus = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "Unverified"),
                    VerifiedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    VerifiedByUserId = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Remarks = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visa_status_history", x => x.Id);
                    table.ForeignKey(
                        name: "FK_visa_status_history_visa_agent_sources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "visa_agent_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_visa_agent_actions_RunId",
                table: "visa_agent_actions",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_visa_agent_actions_SourceId",
                table: "visa_agent_actions",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentActions_IdempotencyKey",
                table: "visa_agent_actions",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentActions_Service_Entity_Applicant",
                table: "visa_agent_actions",
                columns: new[] { "ServiceType", "EntityId", "ApplicantId" });

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentActions_Status_CreatedAtUtc",
                table: "visa_agent_actions",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentRuns_CorrelationId",
                table: "visa_agent_runs",
                column: "CorrelationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentRuns_StartedAtUtc",
                table: "visa_agent_runs",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentRuns_Status",
                table: "visa_agent_runs",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentSources_DedupKey",
                table: "visa_agent_sources",
                column: "DedupKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentSources_MailboxMessageDedup",
                table: "visa_agent_sources",
                columns: new[] { "SourceType", "MailboxAccountId", "ExternalMessageId", "ExternalAttachmentId" },
                unique: true,
                filter: "[ExternalMessageId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VisaAgentSources_ProcessingStatus_ReceivedAtUtc",
                table: "visa_agent_sources",
                columns: new[] { "ProcessingStatus", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VisaMonitoringStates_Monitoring_NextCheck",
                table: "visa_monitoring_states",
                columns: new[] { "MonitoringEnabled", "NextCheckAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VisaMonitoringStates_Service_Entity_AppLevel",
                table: "visa_monitoring_states",
                columns: new[] { "ServiceType", "EntityId" },
                unique: true,
                filter: "[ApplicantId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VisaMonitoringStates_Service_Entity_ApplicantLevel",
                table: "visa_monitoring_states",
                columns: new[] { "ServiceType", "EntityId", "ApplicantId" },
                unique: true,
                filter: "[ApplicantId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_visa_status_history_SourceId",
                table: "visa_status_history",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_VisaStatusHistory_Service_Entity_Applicant",
                table: "visa_status_history",
                columns: new[] { "ServiceType", "EntityId", "ApplicantId" });

            migrationBuilder.CreateIndex(
                name: "IX_VisaStatusHistory_Service_Entity_CreatedAt",
                table: "visa_status_history",
                columns: new[] { "ServiceType", "EntityId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "visa_agent_actions");

            migrationBuilder.DropTable(
                name: "visa_monitoring_states");

            migrationBuilder.DropTable(
                name: "visa_status_history");

            migrationBuilder.DropTable(
                name: "visa_agent_runs");

            migrationBuilder.DropTable(
                name: "visa_agent_sources");
        }
    }
}
