using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Fulfilment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFulfilmentCancelledStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fulfilment_request_status",
                schema: "fulfilment",
                table: "requests");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fulfilment_request_status",
                schema: "fulfilment",
                table: "requests",
                sql: "status BETWEEN 0 AND 3");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fulfilment_request_status",
                schema: "fulfilment",
                table: "requests");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fulfilment_request_status",
                schema: "fulfilment",
                table: "requests",
                sql: "status BETWEEN 0 AND 2");
        }
    }
}
