using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasOperationalPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVisaAgentScheduledTurnOff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DailyQuietHoursEnabled",
                table: "visa_agent_settings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "QuietHoursEndBahrain",
                table: "visa_agent_settings",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuietHoursStartBahrain",
                table: "visa_agent_settings",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ScheduledTurnOffAtUtc",
                table: "visa_agent_settings",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DailyQuietHoursEnabled",
                table: "visa_agent_settings");

            migrationBuilder.DropColumn(
                name: "QuietHoursEndBahrain",
                table: "visa_agent_settings");

            migrationBuilder.DropColumn(
                name: "QuietHoursStartBahrain",
                table: "visa_agent_settings");

            migrationBuilder.DropColumn(
                name: "ScheduledTurnOffAtUtc",
                table: "visa_agent_settings");
        }
    }
}
