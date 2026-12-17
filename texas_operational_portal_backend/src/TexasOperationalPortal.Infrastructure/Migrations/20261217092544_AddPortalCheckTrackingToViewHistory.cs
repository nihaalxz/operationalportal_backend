using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasOperationalPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPortalCheckTrackingToViewHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastPortalCheckedAtUtc",
                table: "ApplicationViewSummaries",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PortalCheckCount",
                table: "ApplicationViewSummaries",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "EventType",
                table: "ApplicationViewEvents",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "PageView");

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewSummaries_ServiceType_EntityId_LastPortalCheckedAtUtc",
                table: "ApplicationViewSummaries",
                columns: new[] { "ServiceType", "EntityId", "LastPortalCheckedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationViewEvents_ServiceType_EntityId_EventType_ViewedAtUtc",
                table: "ApplicationViewEvents",
                columns: new[] { "ServiceType", "EntityId", "EventType", "ViewedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ApplicationViewSummaries_ServiceType_EntityId_LastPortalCheckedAtUtc",
                table: "ApplicationViewSummaries");

            migrationBuilder.DropIndex(
                name: "IX_ApplicationViewEvents_ServiceType_EntityId_EventType_ViewedAtUtc",
                table: "ApplicationViewEvents");

            migrationBuilder.DropColumn(
                name: "LastPortalCheckedAtUtc",
                table: "ApplicationViewSummaries");

            migrationBuilder.DropColumn(
                name: "PortalCheckCount",
                table: "ApplicationViewSummaries");

            migrationBuilder.DropColumn(
                name: "EventType",
                table: "ApplicationViewEvents");
        }
    }
}
