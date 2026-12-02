using Microsoft.AspNetCore.Http.HttpResults;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Application.Shipments;
using Switchyard.Fulfilment.Application.Units;
using Switchyard.Fulfilment.Domain.Requests;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using ActionResult = Microsoft.AspNetCore.Http.HttpResults.Results<
    Microsoft.AspNetCore.Http.HttpResults.Ok<Switchyard.Api.Operations.FulfilmentActionResponse>,
    Microsoft.AspNetCore.Http.HttpResults.NotFound,
    Microsoft.AspNetCore.Http.HttpResults.Conflict<Switchyard.Api.Operations.FulfilmentActionRejectedResponse>,
    Microsoft.AspNetCore.Http.HttpResults.ValidationProblem>;

namespace Switchyard.Api.Operations;

// The operator supplies a fresh action ID per click. It becomes the unit or shipment ID, or the
// causation ID of the events, so a repeated click replays instead of acting twice.
public sealed record FulfilmentActionRequest(Guid ActionId);

public sealed record FulfilmentActionResponse(bool Replayed);

public sealed record FulfilmentActionRejectedResponse(string Reason);

// Explicit operator intents over Fulfilment (ADR-0004), not status edits. Mapped in Development
// only, with the other operations endpoints, until operations sign-in exists.
public static class FulfilmentActionEndpoints
{
    public static IEndpointRouteBuilder MapFulfilmentActionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("/api/operations/orders/{orderId:guid}/fulfilment")
                             .WithTags("Operations");

        group.MapPost("/prepare", PrepareAsync).WithName("PrepareFulfilment");
        group.MapPost("/shipments", PackAsync).WithName("PackFulfilmentShipment");
        group.MapPost("/shipments/{shipmentId:guid}/dispatch", DispatchAsync).WithName("DispatchFulfilmentShipment");
        group.MapPost("/shipments/{shipmentId:guid}/deliver", DeliverAsync).WithName("DeliverFulfilmentShipment");

        return endpoints;
    }

    private static Task<ActionResult> PrepareAsync(
        Guid orderId, FulfilmentActionRequest request, IOperationsFulfilmentQueries queries, FulfilmentDbContext dbContext,
        TimeProvider timeProvider, CancellationToken cancellationToken) =>
        RunAsync(orderId, request, queries, async view =>
        {
            if (view.Units.Any(unit => unit.UnitId == request.ActionId))
            {
                return Replayed();
            }

            var remaining = OperationsFulfilmentActions.RemainingToPrepare(view);

            if (remaining.Count == 0)
            {
                return Rejected("Nothing left to prepare.");
            }

            var result = await new CreateFulfilmentUnitHandler(new EfFulfilmentRequestRepository(dbContext)).HandleAsync(
                new CreateFulfilmentUnitCommand(
                    orderId,
                    request.ActionId,
                    remaining.Select(line => new CreateFulfilmentUnitLine(line.OrderLineId, line.Quantity)).ToArray(),
                    timeProvider.GetUtcNow()),
                cancellationToken);

            return TypedResults.Ok(new FulfilmentActionResponse(result.Replayed));
        }, cancellationToken);

    private static Task<ActionResult> PackAsync(
        Guid orderId, FulfilmentActionRequest request, IOperationsFulfilmentQueries queries, FulfilmentDbContext dbContext,
        TimeProvider timeProvider, CancellationToken cancellationToken) =>
        RunAsync(orderId, request, queries, async view =>
        {
            if (view.Shipments.Any(shipment => shipment.ShipmentId == request.ActionId))
            {
                return Replayed();
            }

            var unpacked = OperationsFulfilmentActions.UnpackedUnitIds(view);

            if (unpacked.Count == 0)
            {
                return Rejected("No prepared items are waiting to be packed.");
            }

            var result = await new CreateShipmentHandler(
                    new EfFulfilmentRequestRepository(dbContext), new EfFulfilmentOutboxStore(dbContext))
                .HandleAsync(
                    new CreateShipmentCommand(orderId, request.ActionId, unpacked, request.ActionId, timeProvider.GetUtcNow()),
                    cancellationToken);

            return TypedResults.Ok(new FulfilmentActionResponse(result.Replayed));
        }, cancellationToken);

    private static Task<ActionResult> DispatchAsync(
        Guid orderId, Guid shipmentId, FulfilmentActionRequest request, IOperationsFulfilmentQueries queries,
        FulfilmentDbContext dbContext, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        RunAsync(orderId, request, queries, async view =>
        {
            var shipment = view.Shipments.SingleOrDefault(candidate => candidate.ShipmentId == shipmentId);

            if (shipment is null)
            {
                return TypedResults.NotFound();
            }

            if (shipment.DispatchedAtUtc is not null)
            {
                return Replayed();
            }

            // The first dispatch also requests payment capture, in the same Fulfilment transaction.
            var result = await new DispatchShipmentHandler(
                    new EfFulfilmentRequestRepository(dbContext), new EfFulfilmentOutboxStore(dbContext))
                .HandleAsync(
                    new DispatchShipmentCommand(orderId, shipmentId, request.ActionId, timeProvider.GetUtcNow()),
                    cancellationToken);

            return TypedResults.Ok(new FulfilmentActionResponse(result.Replayed));
        }, cancellationToken);

    private static Task<ActionResult> DeliverAsync(
        Guid orderId, Guid shipmentId, FulfilmentActionRequest request, IOperationsFulfilmentQueries queries,
        FulfilmentDbContext dbContext, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        RunAsync(orderId, request, queries, async view =>
        {
            var shipment = view.Shipments.SingleOrDefault(candidate => candidate.ShipmentId == shipmentId);

            if (shipment is null)
            {
                return TypedResults.NotFound();
            }

            if (shipment.DispatchedAtUtc is null)
            {
                return Rejected("Not dispatched yet.");
            }

            // Checked here because the domain treats a second delivery at another time as a conflict.
            if (shipment.DeliveredAtUtc is not null)
            {
                return Replayed();
            }

            var result = await new DeliverShipmentHandler(
                    new EfFulfilmentRequestRepository(dbContext), new EfFulfilmentOutboxStore(dbContext))
                .HandleAsync(
                    new DeliverShipmentCommand(orderId, shipmentId, request.ActionId, timeProvider.GetUtcNow()),
                    cancellationToken);

            return TypedResults.Ok(new FulfilmentActionResponse(result.Replayed));
        }, cancellationToken);

    private static async Task<ActionResult> RunAsync(
        Guid orderId,
        FulfilmentActionRequest request,
        IOperationsFulfilmentQueries queries,
        Func<OperationsFulfilmentView, Task<ActionResult>> action,
        CancellationToken cancellationToken)
    {
        if (request.ActionId == Guid.Empty)
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["actionId"] = ["An action ID is required."] });
        }

        var view = await queries.GetByOrderIdAsync(orderId, cancellationToken);

        if (view is null)
        {
            return TypedResults.NotFound();
        }

        try
        {
            return await action(view);
        }
        // Another operator or a cancellation got there first; the domain enforces the same rules.
        catch (Exception exception) when (exception is InvalidOperationException
                                              or FulfilmentUnitConflictException
                                              or FulfilmentShipmentConflictException)
        {
            return Rejected(exception.Message);
        }
    }

    private static Ok<FulfilmentActionResponse> Replayed() => TypedResults.Ok(new FulfilmentActionResponse(Replayed: true));

    private static Conflict<FulfilmentActionRejectedResponse> Rejected(string reason) =>
        TypedResults.Conflict(new FulfilmentActionRejectedResponse(reason));
}
