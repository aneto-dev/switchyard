using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Domain.Eligibility;

namespace Switchyard.Api.Tests;

public sealed class OperationsReturnActionRulesTests
{
    private static readonly Guid OrderId = Guid.NewGuid();
    private static readonly Guid LineId = Guid.NewGuid();
    private static readonly Guid RequestId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DeliveredItemsCanBeAuthorisedForReturn()
    {
        var actions = OperationsReturnActions.Evaluate(View(new OperationsReturnLine(LineId, 3, 1, 1)));

        var authorise = Assert.Single(actions);
        Assert.Equal(OperationsReturnActionKind.Authorise, authorise.Kind);
        Assert.True(authorise.Enabled);
        Assert.Equal(1, authorise.Quantity);
    }

    [Fact]
    public void FullyReturnedLineExplainsWhyItCannotBeAuthorised()
    {
        var authorise = Assert.Single(OperationsReturnActions.Evaluate(View(new OperationsReturnLine(LineId, 2, 1, 1))));

        Assert.False(authorise.Enabled);
        Assert.Equal("Every delivered item is already returned or awaiting return.", authorise.DisabledReason);
    }

    [Fact]
    public void RequestCanBeReceivedUntilEveryItemArrives()
    {
        var partly = OperationsReturnActions.Evaluate(
            View(new OperationsReturnLine(LineId, 3, 2, 1), Request(ReturnRequestStatus.PartiallyReceived, quantity: 3, received: 1)));

        var receive = Assert.Single(partly, action => action.Kind == OperationsReturnActionKind.Receive);
        Assert.True(receive.Enabled);
        Assert.Equal(RequestId, receive.ReturnRequestId);
        Assert.Equal(2, receive.Quantity);

        var done = OperationsReturnActions.Evaluate(
            View(new OperationsReturnLine(LineId, 3, 0, 3), Request(ReturnRequestStatus.Received, quantity: 3, received: 3)));

        Assert.Equal(
            "Already received in full.",
            Assert.Single(done, action => action.Kind == OperationsReturnActionKind.Receive).DisabledReason);
    }

    private static OperationsReturnsView View(OperationsReturnLine line, OperationsReturnRequest? request = null) =>
        new(OrderId, [line], request is null ? [] : [request]);

    private static OperationsReturnRequest Request(ReturnRequestStatus status, int quantity, int received) =>
        new(RequestId, status, quantity, Now, [], [new OperationsReturnRequestLine(LineId, quantity, received)]);
}
