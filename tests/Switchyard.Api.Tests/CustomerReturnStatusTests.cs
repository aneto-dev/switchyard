using Switchyard.Api.Customer;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Application.Refunds;
using Switchyard.Returns.Domain.Eligibility;

namespace Switchyard.Api.Tests;

public sealed class CustomerReturnStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NothingReceivedIsRequested() =>
        Assert.Equal(CustomerReturnState.Requested, CustomerReturnStatus.Describe(Request(quantity: 2, received: 0)));

    [Theory]
    [InlineData(ReturnRefundStatus.Pending, 2, CustomerReturnState.Received)]
    [InlineData(ReturnRefundStatus.Succeeded, 1, CustomerReturnState.Received)]
    [InlineData(ReturnRefundStatus.Succeeded, 2, CustomerReturnState.Refunded)]
    [InlineData(ReturnRefundStatus.Indeterminate, 2, CustomerReturnState.RefundDelayed)]
    [InlineData(ReturnRefundStatus.NotApplied, 2, CustomerReturnState.RefundDelayed)]
    public void ReceiptsMoveTowardsRefunded(ReturnRefundStatus refund, int received, CustomerReturnState expected)
    {
        var request = Request(quantity: 2, received, refund);

        Assert.Equal(expected, CustomerReturnStatus.Describe(request));
        Assert.Equal(10m * received, CustomerReturnStatus.RefundAmount(request));
    }

    private static OperationsReturnRequest Request(int quantity, int received, ReturnRefundStatus? refund = null)
    {
        var receipts = received == 0
            ? []
            : new[]
            {
                new OperationsReturnReceipt(
                    Guid.NewGuid(), received, Now,
                    refund is null ? null : new OperationsReturnRefund(refund.Value, 10m * received, "GBP", null, Now, Now))
            };

        return new OperationsReturnRequest(
            Guid.NewGuid(),
            received == 0 ? ReturnRequestStatus.Authorised :
            received < quantity ? ReturnRequestStatus.PartiallyReceived : ReturnRequestStatus.Received,
            quantity,
            Now,
            receipts,
            [new OperationsReturnRequestLine(Guid.NewGuid(), quantity, received)]);
    }
}
