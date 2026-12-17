using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasOperationalPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationViewHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ApplicationViewSummaries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ServiceType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    DocumentNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CustomerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastProcessingStatus = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    ViewerUserId = table.Column<long>(type: "bigint", nullable: false),
                    ViewerName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    ViewerRole = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    VisitCount = table.Column<int>(type: "int", nullable: false),
                    FirstViewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastViewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApplicationViewSummaries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApplicationViewSummaries_Users_ViewerUserId",
                        column: x => x.ViewerUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ApplicationViewEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SummaryId = table.Column<long>(type: "bigint", nullable: false),
                    ServiceType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    ViewerUserId = table.Column<long>(type: "bigint", nullable: false),
                    ViewerName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    ViewerRole = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    DocumentNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CustomerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ProcessingStatusAtView = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    ViewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApplicationViewEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApplicationViewEvents_ApplicationViewSummaries_SummaryId",
                        column: x => x.SummaryId,
                        principalTable: "ApplicationViewSummaries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewEvents_SummaryId_ViewedAtUtc",
                table: "ApplicationViewEvents",
                columns: new[] { "SummaryId", "ViewedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewEvents_ViewedAtUtc",
                table: "ApplicationViewEvents",
                column: "ViewedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewSummaries_LastViewedAtUtc",
                table: "ApplicationViewSummaries",
                column: "LastViewedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewSummaries_ServiceType_EntityId_ViewerUserId",
                table: "ApplicationViewSummaries",
                columns: new[] { "ServiceType", "EntityId", "ViewerUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewSummaries_ViewerUserId_LastViewedAtUtc",
                table: "ApplicationViewSummaries",
                columns: new[] { "ViewerUserId", "LastViewedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApplicationViewEvents");

            migrationBuilder.DropTable(
                name: "ApplicationViewSummaries");
        }
    }
}
