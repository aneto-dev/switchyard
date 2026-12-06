using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStockDispatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "dispatched_quantity",
                schema: "inventory",
                table: "reservation_requests",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "stock_dispatches",
                schema: "inventory",
                columns: table => new
                {
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sku_code = table.Column<string>(type: "text", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    dispatched_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_stock_dispatches", x => new { x.shipment_id, x.sku_code });
                    table.CheckConstraint("ck_inventory_stock_dispatch_quantity", "quantity > 0");
                    table.CheckConstraint("ck_inventory_stock_dispatch_sku_not_blank", "btrim(sku_code) <> ''");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_reservation_dispatched_quantity",
                schema: "inventory",
                table: "reservation_requests",
                sql: "dispatched_quantity >= 0 AND dispatched_quantity <= quantity AND (dispatched_quantity = 0 OR committed_at_utc IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_stock_dispatches_order",
                schema: "inventory",
                table: "stock_dispatches",
                column: "order_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_dispatches",
                schema: "inventory");

            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_reservation_dispatched_quantity",
                schema: "inventory",
                table: "reservation_requests");

            migrationBuilder.DropColumn(
                name: "dispatched_quantity",
                schema: "inventory",
                table: "reservation_requests");
        }
    }
}
