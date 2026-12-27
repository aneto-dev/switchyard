using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryOutboxTraceParent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "trace_parent",
                schema: "inventory",
                table: "outbox_messages",
                type: "character varying(55)",
                maxLength: 55,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "trace_parent",
                schema: "inventory",
                table: "outbox_messages");
        }
    }
}
