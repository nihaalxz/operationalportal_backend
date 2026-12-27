using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasOperationalPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVisaAgentSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "visa_agent_settings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PortalSyncEnabled = table.Column<bool>(type: "bit", nullable: false),
                    PollIntervalMinutes = table.Column<int>(type: "int", nullable: false, defaultValue: 5),
                    PerVisaCooldownMinutes = table.Column<int>(type: "int", nullable: false, defaultValue: 120),
                    PortalSyncBatchSize = table.Column<int>(type: "int", nullable: false, defaultValue: 15),
                    DelayBetweenChecksMs = table.Column<int>(type: "int", nullable: false, defaultValue: 1000),
                    LiveCheckerTimeoutSeconds = table.Column<int>(type: "int", nullable: false, defaultValue: 60),
                    AutoMoveToGovtProcessing = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    AutoApplyApproval = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    AutoApplyPrinted = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    AutoApplyRejection = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    AgentEnabled = table.Column<bool>(type: "bit", nullable: false),
                    OllamaTimeoutSeconds = table.Column<int>(type: "int", nullable: false, defaultValue: 120),
                    OllamaContextLength = table.Column<int>(type: "int", nullable: false, defaultValue: 4096),
                    OllamaMaxConcurrentRequests = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                    MonitoringMaxRetries = table.Column<int>(type: "int", nullable: false, defaultValue: 3),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visa_agent_settings", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "visa_agent_settings");
        }
    }
}
