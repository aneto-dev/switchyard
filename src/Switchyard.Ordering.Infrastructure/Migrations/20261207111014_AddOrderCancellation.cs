using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Ordering.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderCancellation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_status",
                schema: "ordering",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_order_placement_process_state",
                schema: "ordering",
                table: "order_placement_processes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_status",
                schema: "ordering",
                table: "orders",
                sql: "status IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_order_placement_process_state",
                schema: "ordering",
                table: "order_placement_processes",
                sql: "state BETWEEN 0 AND 9");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_status",
                schema: "ordering",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_order_placement_process_state",
                schema: "ordering",
                table: "order_placement_processes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_status",
                schema: "ordering",
                table: "orders",
                sql: "status IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_order_placement_process_state",
                schema: "ordering",
                table: "order_placement_processes",
                sql: "state BETWEEN 0 AND 8");
        }
    }
}
