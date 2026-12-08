using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasOperationalPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDealCancelSalesmanName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SalesmanName",
                table: "DealCancellationRequests",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SalesmanName",
                table: "DealCancellationRequests");
        }
    }
}
