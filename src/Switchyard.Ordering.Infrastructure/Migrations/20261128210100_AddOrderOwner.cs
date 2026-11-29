using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Ordering.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "owner_reference",
                schema: "ordering",
                table: "orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_orders_owner_reference_created_at_utc_id",
                schema: "ordering",
                table: "orders",
                columns: new[] { "owner_reference", "created_at_utc", "id" },
                filter: "owner_reference IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_owner_reference",
                schema: "ordering",
                table: "orders",
                sql: "owner_reference IS NULL OR owner_reference ~ '^[a-z]+:[^[:space:]]+$'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_orders_owner_reference_created_at_utc_id",
                schema: "ordering",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_owner_reference",
                schema: "ordering",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "owner_reference",
                schema: "ordering",
                table: "orders");
        }
    }
}
