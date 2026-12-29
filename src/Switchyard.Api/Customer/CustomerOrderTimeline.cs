using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.IntegrationContracts.Inventory;
using Switchyard.IntegrationContracts.Ordering;
using Switchyard.IntegrationContracts.Payments;
using Switchyard.Ordering.Application.Operations;
using Switchyard.Ordering.Application.Placement;
using Switchyard.Ordering.Domain.Orders;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Application.Refunds;

namespace Switchyard.Api.Customer;

public enum CustomerTimelineStep
{
    OrderPlaced,
    StockReserved,
    PaymentAuthorised,
    OrderConfirmed,
    Packed,
    Dispatched,
    PaymentTaken,
    Delivered,
    OrderCancelled,
    StockReleaseRequested,
    PaymentReleaseRequested,
    OrderNotCompleted,
    ReturnRequested,
    ReturnReceived,
    Refunded
}

// InProgress is waiting for one of the services, Waiting for a person.
public enum CustomerTimelineStatus
{
    Done,
    InProgress,
    Waiting,
    Problem
}

// OccurredAtUtc is null until the step has happened, or when no context recorded the time.
public sealed record CustomerTimelineEntry(
    CustomerTimelineStep Step, CustomerTimelineStatus Status, DateTimeOffset? OccurredAtUtc);

// The curated business timeline a demo session may see for its own order (ADR-0005). It is built from
// what each context recorded, and leaves out message contents, identifiers and provider details.
public static class CustomerOrderTimeline
{
    public static IReadOnlyList<CustomerTimelineEntry> Build(
        OperationsOrderDetail order, OperationsFulfilmentView? fulfilment, OperationsReturnsView? returns)
    {
        ArgumentNullException.ThrowIfNull(order);

        var entries = new List<CustomerTimelineEntry>
        {
            new(CustomerTimelineStep.OrderPlaced, CustomerTimelineStatus.Done, order.CreatedAtUtc)
        };

        AddPlacement(entries, order, fulfilment);

        // Fulfilment decides a cancellation, and Ordering catches up through the Worker.
        var cancellation = fulfilment?.Status == FulfilmentRequestStatus.Cancelled
            ? fulfilment.Cancellations.LastOrDefault(item => item.Outcome == FulfilmentCancellationOutcome.Accepted)
            : null;

        if (cancellation is not null || order.Status == OrderStatus.Cancelled)
        {
            entries.Add(new(
                CustomerTimelineStep.OrderCancelled, CustomerTimelineStatus.Done, cancellation?.RequestedAtUtc));
            AddRequest(entries, order, CustomerTimelineStep.StockReleaseRequested, ReleaseInventoryReservationV1.MessageType);
            AddRequest(entries, order, CustomerTimelineStep.PaymentReleaseRequested, VoidPaymentV1.MessageType);
        }
        else if (order.Status == OrderStatus.Confirmed)
        {
            entries.AddRange(AfterConfirmation(fulfilment, returns)
                .OrderBy(entry => entry.OccurredAtUtc ?? DateTimeOffset.MaxValue));
        }

        return entries;
    }

    private static void AddPlacement(
        List<CustomerTimelineEntry> entries, OperationsOrderDetail order, OperationsFulfilmentView? fulfilment)
    {
        var pending = order.Status == OrderStatus.Pending;
        // Ordering asks for payment as soon as the last line is reserved.
        var paymentRequestedAt = SentAt(order, AuthorisePaymentV1.MessageType);
        var accepted = order.Status is OrderStatus.Confirmed or OrderStatus.Cancelled;

        if (paymentRequestedAt is null && !accepted)
        {
            var rejected = order.Lines.Any(line => line.ReservationState == OrderPlacementLineState.Rejected);

            entries.Add(new(
                CustomerTimelineStep.StockReserved,
                pending && !rejected ? CustomerTimelineStatus.InProgress : CustomerTimelineStatus.Problem,
                null));

            if (pending && !rejected)
            {
                return;
            }
        }
        else
        {
            entries.Add(new(CustomerTimelineStep.StockReserved, CustomerTimelineStatus.Done, paymentRequestedAt));

            var paymentStatus = order.Payment?.Outcome switch
            {
                PaymentAuthorisationOutcome.Authorised => CustomerTimelineStatus.Done,
                PaymentAuthorisationOutcome.Failed => CustomerTimelineStatus.Problem,
                PaymentAuthorisationOutcome.NeedsAttention when pending => CustomerTimelineStatus.Waiting,
                _ when pending => CustomerTimelineStatus.InProgress,
                _ => accepted ? CustomerTimelineStatus.Done : CustomerTimelineStatus.Problem
            };

            entries.Add(new(
                CustomerTimelineStep.PaymentAuthorised,
                paymentStatus,
                paymentStatus is CustomerTimelineStatus.Done or CustomerTimelineStatus.Problem
                    ? order.Payment?.OutcomeAtUtc
                    : null));

            if (paymentStatus is CustomerTimelineStatus.InProgress or CustomerTimelineStatus.Waiting)
            {
                return;
            }

            if (accepted || (pending && paymentStatus == CustomerTimelineStatus.Done))
            {
                entries.Add(new(
                    CustomerTimelineStep.OrderConfirmed,
                    accepted ? CustomerTimelineStatus.Done
                    : order.Placement?.State == OrderPlacementState.NeedsAttention ? CustomerTimelineStatus.Waiting
                    : CustomerTimelineStatus.InProgress,
                    SentAt(order, OrderConfirmedV1.MessageType) ?? fulfilment?.ConfirmedAtUtc));

                return;
            }
        }

        if (SentAt(order, ReleaseInventoryReservationV1.MessageType) is { } releaseRequestedAt)
        {
            entries.Add(new(
                CustomerTimelineStep.StockReleaseRequested, CustomerTimelineStatus.Done, releaseRequestedAt));
        }

        entries.Add(new(
            CustomerTimelineStep.OrderNotCompleted,
            pending ? CustomerTimelineStatus.InProgress : CustomerTimelineStatus.Problem,
            pending ? null : order.Placement?.UpdatedAtUtc));
    }

    private static IEnumerable<CustomerTimelineEntry> AfterConfirmation(
        OperationsFulfilmentView? fulfilment, OperationsReturnsView? returns)
    {
        if (fulfilment is null)
        {
            yield return new(CustomerTimelineStep.Packed, CustomerTimelineStatus.InProgress, null);
            yield break;
        }

        foreach (var shipment in fulfilment.Shipments)
        {
            yield return new(CustomerTimelineStep.Packed, CustomerTimelineStatus.Done, shipment.CreatedAtUtc);
            yield return ByPerson(CustomerTimelineStep.Dispatched, shipment.DispatchedAtUtc);

            if (shipment.DispatchedAtUtc is not null)
            {
                yield return ByPerson(CustomerTimelineStep.Delivered, shipment.DeliveredAtUtc);
            }
        }

        if (fulfilment.Shipments.Sum(shipment => shipment.ItemQuantity) <
            fulfilment.Lines.Sum(line => line.Quantity - line.CancelledQuantity))
        {
            yield return new(CustomerTimelineStep.Packed, CustomerTimelineStatus.Waiting, null);
        }

        if (fulfilment.Capture.Status != FulfilmentPaymentCaptureStatus.NotRequested)
        {
            yield return fulfilment.Capture.Status switch
            {
                FulfilmentPaymentCaptureStatus.Captured =>
                    new(CustomerTimelineStep.PaymentTaken, CustomerTimelineStatus.Done, fulfilment.Capture.ResolvedAtUtc),
                FulfilmentPaymentCaptureStatus.NotApplied =>
                    new(CustomerTimelineStep.PaymentTaken, CustomerTimelineStatus.Problem, fulfilment.Capture.ResolvedAtUtc),
                _ => new(CustomerTimelineStep.PaymentTaken, CustomerTimelineStatus.InProgress, null)
            };
        }

        foreach (var request in returns?.Requests ?? [])
        {
            yield return new(CustomerTimelineStep.ReturnRequested, CustomerTimelineStatus.Done, request.RequestedAtUtc);

            foreach (var receipt in request.Receipts)
            {
                yield return new(CustomerTimelineStep.ReturnReceived, CustomerTimelineStatus.Done, receipt.ReceivedAtUtc);
                yield return receipt.Refund?.Status switch
                {
                    ReturnRefundStatus.Succeeded =>
                        new(CustomerTimelineStep.Refunded, CustomerTimelineStatus.Done, receipt.Refund.UpdatedAtUtc),
                    ReturnRefundStatus.NotApplied =>
                        new(CustomerTimelineStep.Refunded, CustomerTimelineStatus.Problem, receipt.Refund.UpdatedAtUtc),
                    _ => new(CustomerTimelineStep.Refunded, CustomerTimelineStatus.InProgress, null)
                };
            }

            if (request.Lines.Any(line => line.ReceivedQuantity < line.Quantity))
            {
                yield return new(CustomerTimelineStep.ReturnReceived, CustomerTimelineStatus.Waiting, null);
            }
        }
    }

    private static CustomerTimelineEntry ByPerson(CustomerTimelineStep step, DateTimeOffset? happenedAt) =>
        new(step, happenedAt is null ? CustomerTimelineStatus.Waiting : CustomerTimelineStatus.Done, happenedAt);

    // Ordering only knows that it asked, so the step says no more than that.
    private static void AddRequest(
        List<CustomerTimelineEntry> entries, OperationsOrderDetail order, CustomerTimelineStep step, string messageType)
    {
        if (SentAt(order, messageType) is { } sentAt)
        {
            entries.Add(new(step, CustomerTimelineStatus.Done, sentAt));
        }
        else if (order.Status != OrderStatus.Cancelled)
        {
            entries.Add(new(step, CustomerTimelineStatus.InProgress, null));
        }
    }

    private static DateTimeOffset? SentAt(OperationsOrderDetail order, string messageType) =>
        order.Messages.FirstOrDefault(message => message.MessageType == messageType)?.OccurredAtUtc;
}
