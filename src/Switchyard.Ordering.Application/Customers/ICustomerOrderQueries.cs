using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Ordering.Application.Customers;

// Every query is filtered by owner, so an order owned by someone else is indistinguishable from
// one that does not exist (ADR-0004 object-level authorisation).
public interface ICustomerOrderQueries
{
    Task<IReadOnlyList<CustomerOrderSummary>> ListAsync(OrderOwner owner, int limit, CancellationToken cancellationToken);

    Task<CustomerOrder?> GetAsync(OrderOwner owner, Guid orderId, CancellationToken cancellationToken);
}
