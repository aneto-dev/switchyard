using Microsoft.EntityFrameworkCore;
using Switchyard.Ordering.Application.Customers;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Ordering.Infrastructure.Persistence;

public sealed class EfCustomerOrderQueries : ICustomerOrderQueries
{
    private readonly OrderingDbContext _dbContext;

    public EfCustomerOrderQueries(OrderingDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<IReadOnlyList<CustomerOrderSummary>> ListAsync(
        OrderOwner owner, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var reference = owner.Reference;

        return await _dbContext.Orders
            .AsNoTracking()
            .Where(order => order.OwnerReference == reference)
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(limit)
            .Select(order => new CustomerOrderSummary(
                order.Id,
                order.OrderNumber,
                order.Status,
                _dbContext.OrderPlacementProcesses
                    .Where(process => process.OrderId == order.Id)
                    .Select(process => (OrderPlacementState?)process.State)
                    .FirstOrDefault(),
                order.Lines.Sum(line => line.Quantity * line.UnitPriceAmount),
                order.Lines.OrderBy(line => line.Position).Select(line => line.Currency).First(),
                order.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<CustomerOrder?> GetAsync(OrderOwner owner, Guid orderId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var reference = owner.Reference;

        var order = await _dbContext.Orders
            .AsNoTracking()
            .Include(candidate => candidate.Lines)
            .SingleOrDefaultAsync(
                candidate => candidate.Id == orderId && candidate.OwnerReference == reference,
                cancellationToken);

        if (order is null)
        {
            return null;
        }

        var process = await _dbContext.OrderPlacementProcesses
            .AsNoTracking()
            .Include(candidate => candidate.Lines)
            .SingleOrDefaultAsync(candidate => candidate.OrderId == orderId, cancellationToken);

        var payment = await _dbContext.OrderPaymentAuthorisations
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.OrderId == orderId, cancellationToken);

        var lines = order.Lines
            .OrderBy(line => line.Position)
            .Select(line => new CustomerOrderLine(
                line.Id,
                line.SkuCode,
                line.ProductName,
                line.Quantity,
                line.UnitPriceAmount,
                line.Quantity * line.UnitPriceAmount,
                line.Currency))
            .ToArray();

        return new CustomerOrder(
            order.Id,
            order.OrderNumber,
            order.Status,
            process?.State,
            process?.Lines.Any(line => line.State == OrderPlacementLineState.Rejected) ?? false,
            payment?.Outcome,
            payment?.Outcome == PaymentAuthorisationOutcome.Failed ? payment.Reason : null,
            lines.Sum(line => line.LineTotalAmount),
            lines[0].Currency,
            order.CreatedAtUtc,
            lines);
    }
}
