using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddReservationCommit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "committed_at_utc",
                schema: "inventory",
                table: "reservation_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_reservation_commit_shape",
                schema: "inventory",
                table: "reservation_requests",
                sql: "committed_at_utc IS NULL OR (outcome = 0 AND expired_at_utc IS NULL AND committed_at_utc >= requested_at_utc)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_reservation_commit_shape",
                schema: "inventory",
                table: "reservation_requests");

            migrationBuilder.DropColumn(
                name: "committed_at_utc",
                schema: "inventory",
                table: "reservation_requests");
        }
    }
}
