using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Application.Refunds;

namespace Switchyard.Api.Customer;

// What a customer is told about a return. Like the order state it is deliberately coarse: receipts,
// provider outcomes and identifiers stay in Operations.
public enum CustomerReturnState
{
    Requested,
    Received,
    Refunded,
    RefundDelayed
}

public static class CustomerReturnStatus
{
    public static CustomerReturnState Describe(OperationsReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Receipts.Count == 0)
        {
            return CustomerReturnState.Requested;
        }

        var refunds = request.Receipts.Select(receipt => receipt.Refund?.Status).ToArray();

        // Payments could not confirm the refund, or did not apply it; an operator follows up.
        if (refunds.Any(status => status is ReturnRefundStatus.Indeterminate or ReturnRefundStatus.NotApplied))
        {
            return CustomerReturnState.RefundDelayed;
        }

        return request.Lines.All(line => line.ReceivedQuantity >= line.Quantity) &&
               refunds.All(status => status == ReturnRefundStatus.Succeeded)
            ? CustomerReturnState.Refunded
            : CustomerReturnState.Received;
    }

    // What has been, or is being, refunded so far.
    public static decimal RefundAmount(OperationsReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request.Receipts.Sum(receipt => receipt.Refund?.Amount ?? 0m);
    }
}
