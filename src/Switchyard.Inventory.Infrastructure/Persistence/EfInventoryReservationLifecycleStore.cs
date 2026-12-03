using Microsoft.EntityFrameworkCore;
using Switchyard.Inventory.Application.Ports;
using Switchyard.Inventory.Application.Reservations;
using Switchyard.Inventory.Domain.Reservations;

namespace Switchyard.Inventory.Infrastructure.Persistence;

public sealed class EfInventoryReservationLifecycleStore :
    IInventoryReservationLifecycleStore
{
    private readonly InventoryDbContext _dbContext;

    public EfInventoryReservationLifecycleStore(
        InventoryDbContext dbContext)
    {
        _dbContext =
            dbContext ??
            throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<InventoryReservationReleaseDecision> ReleaseAsync(
        Guid requestId,
        Guid orderId,
        Guid reservationId,
        StockReservationReleaseReason reason,
        DateTimeOffset releasedAtUtc,
        CancellationToken cancellationToken)
    {
        var ownsTransaction =
            _dbContext.Database.CurrentTransaction is null;

        await using var transaction =
            ownsTransaction
                ? await _dbContext.Database.BeginTransactionAsync(
                    cancellationToken)
                : null;

        var reservation =
            await _dbContext.ReservationRequests
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM inventory.reservation_requests
                    WHERE reservation_id = {reservationId}
                    FOR UPDATE
                    """)
                .SingleOrDefaultAsync(
                    cancellationToken);

        if (reservation is null)
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(
                    cancellationToken);
            }

            return new InventoryReservationReleaseDecision(
                requestId,
                orderId,
                reservationId,
                ReleaseInventoryOutcome.NotFound,
                ReleaseReason: null,
                ReleasedAtUtc: null,
                ExpiredAtUtc: null);
        }

        if (reservation.RequestId != requestId ||
            reservation.OrderId != orderId)
        {
            throw new InventoryReservationReleaseConflictException(
                reservationId);
        }

        if (reservation.ReleasedAtUtc is not null)
        {
            var appliedReason =
                reservation.ReleaseReason ??
                throw new InvalidOperationException(
                    "Released reservation is missing its release reason.");

            if (transaction is not null)
            {
                await transaction.CommitAsync(
                    cancellationToken);
            }

            return new InventoryReservationReleaseDecision(
                reservation.RequestId,
                reservation.OrderId,
                reservationId,
                ReleaseInventoryOutcome.AlreadyReleased,
                appliedReason,
                reservation.ReleasedAtUtc,
                ExpiredAtUtc: null);
        }

        if (reservation.ExpiredAtUtc is not null)
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(
                    cancellationToken);
            }

            return new InventoryReservationReleaseDecision(
                reservation.RequestId,
                reservation.OrderId,
                reservationId,
                ReleaseInventoryOutcome.AlreadyExpired,
                ReleaseReason: null,
                ReleasedAtUtc: null,
                reservation.ExpiredAtUtc);
        }

        await ReturnStockAsync(
            reservation,
            cancellationToken);

        reservation.ReleasedAtUtc =
            releasedAtUtc;

        reservation.ReleaseReason =
            reason;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(
                cancellationToken);
        }

        return new InventoryReservationReleaseDecision(
            reservation.RequestId,
            reservation.OrderId,
            reservationId,
            ReleaseInventoryOutcome.Released,
            reason,
            reservation.ReleasedAtUtc,
            ExpiredAtUtc: null);
    }

    public async Task<CommitInventoryReservationResult> CommitAsync(
        Guid requestId,
        Guid orderId,
        Guid reservationId,
        DateTimeOffset committedAtUtc,
        CancellationToken cancellationToken)
    {
        var ownsTransaction = _dbContext.Database.CurrentTransaction is null;

        await using var transaction =
            ownsTransaction
                ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
                : null;

        // Locks the row so a concurrent release or expiry cannot interleave with the commit.
        var reservation = await _dbContext.ReservationRequests
            .FromSqlInterpolated(
                $"""
                SELECT *
                FROM inventory.reservation_requests
                WHERE reservation_id = {reservationId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);

        if (reservation is not null &&
            (reservation.RequestId != requestId || reservation.OrderId != orderId))
        {
            throw new InventoryReservationCommitConflictException(reservationId);
        }

        var result = reservation switch
        {
            null => new CommitInventoryReservationResult(CommitInventoryOutcome.NotFound, null),
            { CommittedAtUtc: not null } =>
                new CommitInventoryReservationResult(CommitInventoryOutcome.AlreadyCommitted, reservation.CommittedAtUtc),
            { ReleasedAtUtc: not null } =>
                new CommitInventoryReservationResult(CommitInventoryOutcome.AlreadyReleased, null),
            { ExpiredAtUtc: not null } =>
                new CommitInventoryReservationResult(CommitInventoryOutcome.AlreadyExpired, null),
            _ => null
        };

        if (result is null)
        {
            reservation!.CommittedAtUtc = committedAtUtc;
            await _dbContext.SaveChangesAsync(cancellationToken);
            result = new CommitInventoryReservationResult(CommitInventoryOutcome.Committed, committedAtUtc);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return result;
    }

    public async Task<bool> RecordDispatchAsync(
        Guid orderId,
        Guid shipmentId,
        IReadOnlyList<DispatchedStockLine> lines,
        DateTimeOffset dispatchedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var ownsTransaction = _dbContext.Database.CurrentTransaction is null;

        await using var transaction =
            ownsTransaction
                ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
                : null;

        var recorded = await _dbContext.StockDispatches
            .Where(dispatch => dispatch.ShipmentId == shipmentId)
            .OrderBy(dispatch => dispatch.SkuCode)
            .ToListAsync(cancellationToken);

        if (recorded.Count > 0)
        {
            var matches = recorded.Count == lines.Count &&
                          recorded.Zip(lines).All(pair =>
                              pair.First.OrderId == orderId &&
                              string.Equals(pair.First.SkuCode, pair.Second.SkuCode, StringComparison.Ordinal) &&
                              pair.First.Quantity == pair.Second.Quantity);

            if (!matches)
            {
                throw new InventoryDispatchMismatchException(
                    $"Shipment '{shipmentId}' was already recorded with different lines.");
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return false;
        }

        foreach (var line in lines)
        {
            // Locks the order's live reservations for the SKU so a release or expiry cannot interleave.
            var reservations = await _dbContext.ReservationRequests
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM inventory.reservation_requests
                    WHERE order_id = {orderId}
                      AND sku_code = {line.SkuCode}
                      AND outcome = 0
                      AND released_at_utc IS NULL
                      AND expired_at_utc IS NULL
                      AND dispatched_quantity < quantity
                    ORDER BY requested_at_utc, request_id
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);

            var held = reservations.Sum(reservation => reservation.Quantity - reservation.DispatchedQuantity);

            if (held < line.Quantity)
            {
                throw new InventoryDispatchMismatchException(
                    $"Shipment '{shipmentId}' dispatched {line.Quantity} of '{line.SkuCode}' for order '{orderId}', " +
                    $"but Inventory holds {held}.");
            }

            var remaining = line.Quantity;

            foreach (var reservation in reservations)
            {
                var take = Math.Min(remaining, reservation.Quantity - reservation.DispatchedQuantity);

                if (take == 0)
                {
                    break;
                }

                reservation.DispatchedQuantity += take;

                // The commit message may still be on its way; shipping the stock settles it.
                reservation.CommittedAtUtc ??= dispatchedAtUtc > reservation.RequestedAtUtc
                    ? dispatchedAtUtc
                    : reservation.RequestedAtUtc;

                remaining -= take;
            }

            var affectedRows = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE inventory.stock_items
                SET on_hand_quantity = on_hand_quantity - {line.Quantity},
                    reserved_quantity = reserved_quantity - {line.Quantity}
                WHERE sku_code = {line.SkuCode}
                  AND reserved_quantity >= {line.Quantity};
                """,
                cancellationToken);

            if (affectedRows != 1)
            {
                throw new InvalidOperationException(
                    $"Unable to take dispatched stock of '{line.SkuCode}' for shipment '{shipmentId}'.");
            }

            _dbContext.StockDispatches.Add(new StockDispatchRecord
            {
                ShipmentId = shipmentId,
                SkuCode = line.SkuCode,
                OrderId = orderId,
                Quantity = line.Quantity,
                DispatchedAtUtc = dispatchedAtUtc
            });
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return true;
    }

    public async Task<int> ExpireAsync(
        DateTimeOffset expiredAtUtc,
        int batchSize,
        CancellationToken cancellationToken)
    {
        await using var transaction =
            await _dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        var reservations =
            await _dbContext.ReservationRequests
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM inventory.reservation_requests
                    WHERE outcome = 0
                      AND released_at_utc IS NULL
                      AND expired_at_utc IS NULL
                      AND committed_at_utc IS NULL
                      AND expires_at_utc <= {expiredAtUtc}
                    ORDER BY expires_at_utc, request_id
                    FOR UPDATE SKIP LOCKED
                    LIMIT {batchSize}
                    """)
                .ToListAsync(
                    cancellationToken);

        foreach (var reservation in reservations)
        {
            await ReturnStockAsync(
                reservation,
                cancellationToken);

            reservation.ExpiredAtUtc =
                expiredAtUtc;
        }

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        await transaction.CommitAsync(
            cancellationToken);

        return reservations.Count;
    }

    private async Task ReturnStockAsync(
        ReservationRequestRecord reservation,
        CancellationToken cancellationToken)
    {
        // Stock that already shipped has left the warehouse; only what is still held goes back.
        var heldQuantity = reservation.Quantity - reservation.DispatchedQuantity;

        if (heldQuantity == 0)
        {
            return;
        }

        var affectedRows =
            await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE inventory.stock_items
                SET reserved_quantity = reserved_quantity - {heldQuantity}
                WHERE sku_code = {reservation.SkuCode}
                  AND reserved_quantity >= {heldQuantity};
                """,
                cancellationToken);

        if (affectedRows != 1)
        {
            throw new InvalidOperationException(
                $"Unable to return reserved stock for reservation '{reservation.ReservationId}'.");
        }
    }
}
