namespace Switchyard.Returns.Application.Operations;

public enum OperationsReturnActionKind
{
    Authorise,
    Receive
}

// An action an operator could take now, or the reason they cannot. Authorise is per order line and
// Receive per return request; Quantity is the most the action can cover. The commands enforce the
// same rules; this exists so the UI can explain a disabled button instead of failing on click.
public sealed record OperationsReturnAction(
    OperationsReturnActionKind Kind,
    Guid? OrderLineId,
    Guid? ReturnRequestId,
    int Quantity,
    bool Enabled,
    string? DisabledReason);

public static class OperationsReturnActions
{
    public static IReadOnlyList<OperationsReturnAction> Evaluate(OperationsReturnsView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var actions = new List<OperationsReturnAction>();

        foreach (var line in view.Lines)
        {
            var returnable = ReturnableQuantity(line);

            actions.Add(returnable > 0
                ? new(OperationsReturnActionKind.Authorise, line.OrderLineId, null, returnable, Enabled: true, null)
                : new(OperationsReturnActionKind.Authorise, line.OrderLineId, null, 0, Enabled: false,
                      "Every delivered item is already returned or awaiting return."));
        }

        foreach (var request in view.Requests)
        {
            var outstanding = Outstanding(request).Sum(line => line.Quantity);

            actions.Add(outstanding > 0
                ? new(OperationsReturnActionKind.Receive, null, request.ReturnRequestId, outstanding, Enabled: true, null)
                : new(OperationsReturnActionKind.Receive, null, request.ReturnRequestId, 0, Enabled: false,
                      "Already received in full."));
        }

        return actions;
    }

    public static int ReturnableQuantity(OperationsReturnLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return line.DeliveredQuantity - line.AuthorisedReturnQuantity - line.ReturnedQuantity;
    }

    // Quantity per order line that the request authorised but no receipt has covered yet.
    public static IReadOnlyList<(Guid OrderLineId, int Quantity)> Outstanding(OperationsReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request.Lines
            .Select(line => (line.OrderLineId, Quantity: line.Quantity - line.ReceivedQuantity))
            .Where(line => line.Quantity > 0)
            .ToArray();
    }
}
