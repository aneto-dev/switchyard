using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.Returns.Application.Operations;

namespace Switchyard.Api.Customer;

// Lets a demo session play the warehouse for its own order (ADR-0005). Off unless a deployment
// turns it on: a real shop's customers must not be able to do this.
public sealed class DemoOrderStepOptions
{
    public const string SectionName = "DemoOrderSteps";

    public bool Enabled { get; set; }
}

// The whole allowlist. Each one runs the matching operator action.
public enum DemoOrderStep
{
    Pack,
    Dispatch,
    Deliver,
    ReceiveReturn
}

// The target is the shipment or return request the step applies to, and is never sent to the customer.
public sealed record NextDemoOrderStep(DemoOrderStep Step, Guid? TargetId = null);

public static class DemoOrderSteps
{
    // The one step a person has to do next, or null while a service is working or nothing is left.
    public static NextDemoOrderStep? Next(OperationsFulfilmentView? fulfilment, OperationsReturnsView? returns)
    {
        if (fulfilment is null || fulfilment.Status == FulfilmentRequestStatus.Cancelled)
        {
            return null;
        }

        if (OperationsFulfilmentActions.RemainingToPrepare(fulfilment).Count > 0 ||
            OperationsFulfilmentActions.UnpackedUnitIds(fulfilment).Count > 0)
        {
            return new(DemoOrderStep.Pack);
        }

        if (fulfilment.Shipments.FirstOrDefault(shipment => shipment.DispatchedAtUtc is null) is { } packed)
        {
            return new(DemoOrderStep.Dispatch, packed.ShipmentId);
        }

        if (fulfilment.Shipments.FirstOrDefault(shipment => shipment.DeliveredAtUtc is null) is { } dispatched)
        {
            return new(DemoOrderStep.Deliver, dispatched.ShipmentId);
        }

        return returns?.Requests.FirstOrDefault(request => OperationsReturnActions.Outstanding(request).Count > 0)
            is { } returning
            ? new(DemoOrderStep.ReceiveReturn, returning.ReturnRequestId)
            : null;
    }
}
