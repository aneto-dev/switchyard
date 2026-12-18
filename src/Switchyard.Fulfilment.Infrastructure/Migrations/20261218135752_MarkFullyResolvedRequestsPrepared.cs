using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Switchyard.Fulfilment.Infrastructure.Migrations
{
    // A request is now Prepared once every unit that was not cancelled has been prepared.
    // Requests saved under the old rule stayed PartiallyPrepared, and loading them would fail
    // the status check, so move them across.
    /// <inheritdoc />
    public partial class MarkFullyResolvedRequestsPrepared : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE fulfilment.requests AS request
                SET status = 2
                WHERE request.status = 1
                  AND NOT EXISTS (
                      SELECT 1
                      FROM fulfilment.request_lines AS line
                      WHERE line.order_id = request.order_id
                        AND line.prepared_quantity + line.cancelled_quantity <> line.quantity);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE fulfilment.requests AS request
                SET status = 1
                WHERE request.status = 2
                  AND EXISTS (
                      SELECT 1
                      FROM fulfilment.request_lines AS line
                      WHERE line.order_id = request.order_id
                        AND line.prepared_quantity <> line.quantity);
                """);
        }
    }
}
