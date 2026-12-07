using Switchyard.Ordering.Domain.Orders;

namespace Switchyard.Ordering.Application.Placement;

public sealed class OrderPlacementProcess
{
    private readonly OrderPlacementLine[] _lines;
    private readonly IReadOnlyList<OrderPlacementLine> _readOnlyLines;

    private OrderPlacementProcess(
        OrderId orderId,
        OrderPlacementState state,
        Guid? paymentAuthorisationRequestId,
        DateTimeOffset startedAtUtc,
        DateTimeOffset updatedAtUtc,
        IReadOnlyList<OrderPlacementLine> lines)
    {
        OrderId = orderId;
        State = state;
        PaymentAuthorisationRequestId = paymentAuthorisationRequestId;
        StartedAtUtc = startedAtUtc.ToUniversalTime();
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
        _lines = lines.ToArray();
        _readOnlyLines = Array.AsReadOnly(_lines);
    }

    public OrderId OrderId { get; }
    public OrderPlacementState State { get; private set; }
    public Guid? PaymentAuthorisationRequestId { get; private set; }
    public DateTimeOffset StartedAtUtc { get; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public IReadOnlyList<OrderPlacementLine> Lines => _readOnlyLines;

    public static OrderPlacementProcess Start(
        Order order,
        DateTimeOffset startedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (order.Status != OrderStatus.Pending)
        {
            throw new InvalidOperationException(
                "Order placement can start only for a pending order.");
        }

        var lines = order.Lines
            .Select(OrderPlacementLine.Start)
            .ToArray();

        return new OrderPlacementProcess(
            order.Id,
            OrderPlacementState.AwaitingInventory,
            paymentAuthorisationRequestId: null,
            startedAtUtc,
            startedAtUtc,
            lines);
    }

    public OrderPlacementInventoryTransition RecordInventoryReserved(
        Guid requestId,
        OrderLineId orderLineId,
        string skuCode,
        int quantity,
        Guid reservationId,
        DateTimeOffset reservationExpiresAtUtc,
        Guid paymentAuthorisationRequestId,
        DateTimeOffset updatedAtUtc)
    {
        if (reservationId == Guid.Empty)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory reserved outcome requires a reservation ID.");
        }

        if (reservationExpiresAtUtc == default)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory reserved outcome requires a reservation expiry.");
        }

        if (paymentAuthorisationRequestId == Guid.Empty)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Payment authorisation request ID cannot be empty.");
        }

        var normalizedExpiresAtUtc =
            reservationExpiresAtUtc.ToUniversalTime();

        var normalizedUpdatedAtUtc =
            updatedAtUtc.ToUniversalTime();

        var index = FindLineIndex(
            requestId,
            orderLineId,
            skuCode,
            quantity);

        var line =
            _lines[index];

        if (line.ReservationId == reservationId &&
            line.State is (
                OrderPlacementLineState.Reserved or
                OrderPlacementLineState.AwaitingRelease or
                OrderPlacementLineState.Released or
                OrderPlacementLineState.Expired))
        {
            var expiryWasMissing =
                !line.ReservationExpiresAtUtc.HasValue;

            if (expiryWasMissing)
            {
                _lines[index] = RehydrateLine(
                    line,
                    line.State,
                    reservationId,
                    normalizedExpiresAtUtc);

                line =
                    _lines[index];
            }
            else
            {
                EnsureReservationExpiryMatches(
                    line,
                    normalizedExpiresAtUtc);
            }

            if (line.State == OrderPlacementLineState.Reserved &&
                State == OrderPlacementState.CompensatingInventory)
            {
                _lines[index] = RehydrateLine(
                    line,
                    OrderPlacementLineState.AwaitingRelease,
                    reservationId);

                Touch(
                    normalizedUpdatedAtUtc);

                return new OrderPlacementInventoryTransition(
                    Changed: true,
                    AuthorisePayment: false,
                    FailPlacement: false,
                    new[]
                    {
                        new OrderPlacementRelease(
                            line.ReservationRequestId,
                            reservationId)
                    });
            }

            if (expiryWasMissing &&
                line.State == OrderPlacementLineState.Reserved &&
                State == OrderPlacementState.AwaitingInventory &&
                normalizedExpiresAtUtc <= normalizedUpdatedAtUtc)
            {
                return BeginInventoryCompensation(
                    normalizedUpdatedAtUtc);
            }

            if (expiryWasMissing)
            {
                Touch(
                    normalizedUpdatedAtUtc);

                return new OrderPlacementInventoryTransition(
                    Changed: true,
                    AuthorisePayment: false,
                    FailPlacement: false,
                    Array.Empty<OrderPlacementRelease>());
            }

            return OrderPlacementInventoryTransition.None;
        }

        if (line.State != OrderPlacementLineState.AwaitingReservation)
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Inventory reserved outcome conflicts with line state '{line.State}'.");
        }

        if (State == OrderPlacementState.AwaitingInventory)
        {
            _lines[index] = RehydrateLine(
                line,
                OrderPlacementLineState.Reserved,
                reservationId,
                normalizedExpiresAtUtc);

            var hasInvalidReservation =
                _lines.Any(
                    candidate =>
                        candidate.State ==
                            OrderPlacementLineState.Reserved &&
                        (!candidate.ReservationExpiresAtUtc.HasValue ||
                         candidate.ReservationExpiresAtUtc.Value <=
                            normalizedUpdatedAtUtc));

            if (hasInvalidReservation)
            {
                return BeginInventoryCompensation(
                    normalizedUpdatedAtUtc);
            }

            var authorisePayment =
                _lines.All(
                    candidate =>
                        candidate.State ==
                        OrderPlacementLineState.Reserved);

            if (authorisePayment)
            {
                State = OrderPlacementState.AwaitingPayment;

                PaymentAuthorisationRequestId =
                    paymentAuthorisationRequestId;
            }

            Touch(
                normalizedUpdatedAtUtc);

            return new OrderPlacementInventoryTransition(
                Changed: true,
                AuthorisePayment: authorisePayment,
                FailPlacement: false,
                Array.Empty<OrderPlacementRelease>());
        }

        if (State == OrderPlacementState.CompensatingInventory)
        {
            _lines[index] = RehydrateLine(
                line,
                OrderPlacementLineState.AwaitingRelease,
                reservationId,
                normalizedExpiresAtUtc);

            Touch(
                normalizedUpdatedAtUtc);

            return new OrderPlacementInventoryTransition(
                Changed: true,
                AuthorisePayment: false,
                FailPlacement: false,
                new[]
                {
                    new OrderPlacementRelease(
                        line.ReservationRequestId,
                        reservationId)
                });
        }

        throw new OrderPlacementInventoryOutcomeException(
            $"Inventory reserved outcome cannot advance process state '{State}'.");
    }

    public OrderPlacementInventoryTransition RecordInventoryRejected(
        Guid requestId,
        OrderLineId orderLineId,
        string skuCode,
        int quantity,
        DateTimeOffset updatedAtUtc)
    {
        var index = FindLineIndex(
            requestId,
            orderLineId,
            skuCode,
            quantity);
        var line = _lines[index];

        if (line.State == OrderPlacementLineState.Rejected)
        {
            return OrderPlacementInventoryTransition.None;
        }

        if (line.State != OrderPlacementLineState.AwaitingReservation)
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Inventory rejected outcome conflicts with line state '{line.State}'.");
        }

        if (State is not (
            OrderPlacementState.AwaitingInventory or
            OrderPlacementState.CompensatingInventory))
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Inventory rejected outcome cannot advance process state '{State}'.");
        }

        _lines[index] = RehydrateLine(
            line,
            OrderPlacementLineState.Rejected,
            reservationId: null);

        State = OrderPlacementState.CompensatingInventory;

        var releases =
            new List<OrderPlacementRelease>();

        for (var lineIndex = 0; lineIndex < _lines.Length; lineIndex++)
        {
            var candidate = _lines[lineIndex];

            if (candidate.State != OrderPlacementLineState.Reserved)
            {
                continue;
            }

            var reservationId =
                candidate.ReservationId ??
                throw new OrderPlacementInventoryOutcomeException(
                    "A reserved placement line is missing its reservation ID.");

            _lines[lineIndex] = RehydrateLine(
                candidate,
                OrderPlacementLineState.AwaitingRelease,
                reservationId);

            releases.Add(
                new OrderPlacementRelease(
                    candidate.ReservationRequestId,
                    reservationId));
        }

        var failPlacement =
            _lines.All(
                candidate =>
                    candidate.State is
                        OrderPlacementLineState.Rejected or
                        OrderPlacementLineState.Released or
                        OrderPlacementLineState.Expired);

        if (failPlacement)
        {
            State = OrderPlacementState.Failed;
        }

        Touch(updatedAtUtc);

        return new OrderPlacementInventoryTransition(
            Changed: true,
            AuthorisePayment: false,
            FailPlacement: failPlacement,
            releases.AsReadOnly());
    }

    public OrderPlacementInventoryTransition RecordInventoryReleased(
        Guid requestId,
        Guid reservationId,
        DateTimeOffset updatedAtUtc)
    {
        return RecordInventoryCompensationCompleted(
            requestId,
            reservationId,
            OrderPlacementLineState.Released,
            updatedAtUtc);
    }

    public OrderPlacementInventoryTransition RecordInventoryExpired(
        Guid requestId,
        Guid reservationId,
        DateTimeOffset updatedAtUtc)
    {
        if (State is
            OrderPlacementState.AwaitingPayment or
            OrderPlacementState.PaymentIndeterminate or
            OrderPlacementState.NeedsAttention)
        {
            if (reservationId == Guid.Empty)
            {
                throw new OrderPlacementInventoryOutcomeException(
                    "Inventory expired outcome requires a reservation ID.");
            }

            var index =
                FindLineIndex(
                    requestId);

            var line =
                _lines[index];

            if (line.State == OrderPlacementLineState.Expired &&
                line.ReservationId == reservationId)
            {
                return OrderPlacementInventoryTransition.None;
            }

            if (line.State != OrderPlacementLineState.Reserved ||
                line.ReservationId != reservationId)
            {
                throw new OrderPlacementInventoryOutcomeException(
                    "Inventory expiry during payment does not match the retained reservation.");
            }

            _lines[index] =
                RehydrateLine(
                    line,
                    OrderPlacementLineState.Expired,
                    reservationId);

            State =
                OrderPlacementState.NeedsAttention;

            Touch(
                updatedAtUtc);

            return new OrderPlacementInventoryTransition(
                Changed: true,
                AuthorisePayment: false,
                FailPlacement: false,
                Array.Empty<OrderPlacementRelease>());
        }

        return RecordInventoryCompensationCompleted(
            requestId,
            reservationId,
            OrderPlacementLineState.Expired,
            updatedAtUtc);
    }

    public OrderPlacementPaymentTransition RecordPaymentAuthorised(
        Guid requestId,
        DateTimeOffset updatedAtUtc)
    {
        EnsurePaymentAuthorisationRequestMatches(
            requestId);

        if (State == OrderPlacementState.Confirmed)
        {
            return OrderPlacementPaymentTransition.None;
        }

        if (State is not (
            OrderPlacementState.AwaitingPayment or
            OrderPlacementState.PaymentIndeterminate or
            OrderPlacementState.NeedsAttention))
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment authorised outcome cannot advance process state '{State}'.");
        }

        var normalizedUpdatedAtUtc =
            updatedAtUtc.ToUniversalTime();

        if (State == OrderPlacementState.NeedsAttention &&
            _lines.Any(
                line =>
                    line.State !=
                    OrderPlacementLineState.Reserved))
        {
            return OrderPlacementPaymentTransition.None;
        }

        EnsureAllLinesRemainReserved();

        if (_lines.Any(
                line =>
                    line.ReservationExpiresAtUtc!.Value <=
                    normalizedUpdatedAtUtc))
        {
            if (State == OrderPlacementState.NeedsAttention)
            {
                return OrderPlacementPaymentTransition.None;
            }

            State =
                OrderPlacementState.NeedsAttention;

            Touch(
                normalizedUpdatedAtUtc);

            return new OrderPlacementPaymentTransition(
                Changed: true,
                ConfirmOrder: false,
                FailOrder: false,
                Array.Empty<OrderPlacementRelease>());
        }

        State =
            OrderPlacementState.Confirming;

        Touch(
            normalizedUpdatedAtUtc);

        return new OrderPlacementPaymentTransition(
            Changed: true,
            ConfirmOrder: true,
            FailOrder: false,
            Array.Empty<OrderPlacementRelease>());
    }

    public void CompleteConfirmation(
        DateTimeOffset updatedAtUtc)
    {
        if (State != OrderPlacementState.Confirming)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Order confirmation cannot complete from process state '{State}'.");
        }

        EnsureAllLinesRemainReserved();

        State =
            OrderPlacementState.Confirmed;

        Touch(
            updatedAtUtc);
    }

    public OrderPlacementPaymentTransition RecordPaymentFailed(
        Guid requestId,
        DateTimeOffset updatedAtUtc)
    {
        EnsurePaymentAuthorisationRequestMatches(
            requestId);

        if (State is
            OrderPlacementState.CompensatingInventory or
            OrderPlacementState.Failed)
        {
            return OrderPlacementPaymentTransition.None;
        }

        if (State == OrderPlacementState.Confirmed)
        {
            throw new OrderPlacementPaymentOutcomeException(
                "A failed payment outcome conflicts with an already confirmed placement.");
        }

        if (State is not (
            OrderPlacementState.AwaitingPayment or
            OrderPlacementState.PaymentIndeterminate or
            OrderPlacementState.NeedsAttention))
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment failed outcome cannot advance process state '{State}'.");
        }

        var releases =
            new List<OrderPlacementRelease>(
                _lines.Length);

        for (var lineIndex = 0; lineIndex < _lines.Length; lineIndex++)
        {
            var line =
                _lines[lineIndex];

            if (line.State == OrderPlacementLineState.Reserved)
            {
                var reservationId =
                    line.ReservationId ??
                    throw new OrderPlacementPaymentOutcomeException(
                        "Payment compensation requires a reservation ID for every reserved order line.");

                _lines[lineIndex] =
                    RehydrateLine(
                        line,
                        OrderPlacementLineState.AwaitingRelease,
                        reservationId);

                releases.Add(
                    new OrderPlacementRelease(
                        line.ReservationRequestId,
                        reservationId));

                continue;
            }

            if (line.State is
                OrderPlacementLineState.Rejected or
                OrderPlacementLineState.Released or
                OrderPlacementLineState.Expired)
            {
                continue;
            }

            throw new OrderPlacementPaymentOutcomeException(
                $"Payment compensation cannot advance line state '{line.State}'.");
        }

        var failOrder =
            _lines.All(
                line =>
                    line.State is
                        OrderPlacementLineState.Rejected or
                        OrderPlacementLineState.Released or
                        OrderPlacementLineState.Expired);

        State =
            failOrder
                ? OrderPlacementState.Failed
                : OrderPlacementState.CompensatingInventory;

        Touch(
            updatedAtUtc);

        return new OrderPlacementPaymentTransition(
            Changed: true,
            ConfirmOrder: false,
            FailOrder: failOrder,
            releases.AsReadOnly());
    }

    public OrderPlacementPaymentTransition RecordPaymentIndeterminate(
        Guid requestId,
        DateTimeOffset updatedAtUtc)
    {
        EnsurePaymentAuthorisationRequestMatches(
            requestId);

        if (State == OrderPlacementState.PaymentIndeterminate)
        {
            return OrderPlacementPaymentTransition.None;
        }

        if (State is
            OrderPlacementState.Confirmed or
            OrderPlacementState.CompensatingInventory or
            OrderPlacementState.Failed or
            OrderPlacementState.NeedsAttention)
        {
            return OrderPlacementPaymentTransition.None;
        }

        if (State != OrderPlacementState.AwaitingPayment)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment indeterminate outcome cannot advance process state '{State}'.");
        }

        var normalizedUpdatedAtUtc =
            updatedAtUtc.ToUniversalTime();

        EnsureAllLinesRemainReserved();

        State =
            _lines.Any(
                line =>
                    line.ReservationExpiresAtUtc!.Value <=
                    normalizedUpdatedAtUtc)
                ? OrderPlacementState.NeedsAttention
                : OrderPlacementState.PaymentIndeterminate;

        Touch(
            normalizedUpdatedAtUtc);

        return new OrderPlacementPaymentTransition(
            Changed: true,
            ConfirmOrder: false,
            FailOrder: false,
            Array.Empty<OrderPlacementRelease>());
    }

    public OrderPlacementPaymentTransition RecordPaymentNeedsAttention(
        Guid requestId,
        DateTimeOffset updatedAtUtc)
    {
        EnsurePaymentAuthorisationRequestMatches(
            requestId);

        if (State == OrderPlacementState.NeedsAttention)
        {
            return OrderPlacementPaymentTransition.None;
        }

        if (State is
            OrderPlacementState.Confirmed or
            OrderPlacementState.CompensatingInventory or
            OrderPlacementState.Failed)
        {
            return OrderPlacementPaymentTransition.None;
        }

        if (State is not (
            OrderPlacementState.AwaitingPayment or
            OrderPlacementState.PaymentIndeterminate))
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment NeedsAttention outcome cannot advance process state '{State}'.");
        }

        State =
            OrderPlacementState.NeedsAttention;

        Touch(
            updatedAtUtc);

        return new OrderPlacementPaymentTransition(
            Changed: true,
            ConfirmOrder: false,
            FailOrder: false,
            Array.Empty<OrderPlacementRelease>());
    }

    public static OrderPlacementProcess Rehydrate(
        OrderId orderId,
        OrderPlacementState state,
        Guid? paymentAuthorisationRequestId,
        DateTimeOffset startedAtUtc,
        DateTimeOffset updatedAtUtc,
        IEnumerable<OrderPlacementLine> lines)
    {
        ArgumentNullException.ThrowIfNull(orderId);
        ArgumentNullException.ThrowIfNull(lines);

        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(
                nameof(state),
                state,
                "Unknown order-placement state.");
        }

        if (updatedAtUtc < startedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(updatedAtUtc),
                "Updated time cannot be before start time.");
        }

        if (paymentAuthorisationRequestId == Guid.Empty)
        {
            throw new ArgumentException(
                "Payment authorisation request ID cannot be empty.",
                nameof(paymentAuthorisationRequestId));
        }

        if (state is
            OrderPlacementState.AwaitingPayment or
            OrderPlacementState.PaymentIndeterminate or
            OrderPlacementState.Confirming or
            OrderPlacementState.Confirmed or
            OrderPlacementState.Cancelled &&
            paymentAuthorisationRequestId is null)
        {
            throw new ArgumentException(
                $"Order-placement state '{state}' requires a payment authorisation request ID.",
                nameof(paymentAuthorisationRequestId));
        }

        var materializedLines = lines.ToArray();

        if (materializedLines.Length == 0)
        {
            throw new ArgumentException(
                "Order placement requires at least one line.",
                nameof(lines));
        }

        if (materializedLines
            .GroupBy(line => line.OrderLineId)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "Order-placement line IDs must be unique.",
                nameof(lines));
        }

        if (materializedLines
            .GroupBy(line => line.ReservationRequestId)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "Reservation request IDs must be unique.",
                nameof(lines));
        }

        return new OrderPlacementProcess(
            orderId,
            state,
            paymentAuthorisationRequestId,
            startedAtUtc,
            updatedAtUtc,
            materializedLines);
    }

    private OrderPlacementInventoryTransition RecordInventoryCompensationCompleted(
        Guid requestId,
        Guid reservationId,
        OrderPlacementLineState completedState,
        DateTimeOffset updatedAtUtc)
    {
        if (reservationId == Guid.Empty)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory compensation outcome requires a reservation ID.");
        }

        if (completedState is not (
            OrderPlacementLineState.Released or
            OrderPlacementLineState.Expired))
        {
            throw new ArgumentOutOfRangeException(
                nameof(completedState),
                completedState,
                "Inventory compensation completion state is invalid.");
        }

        var index =
            FindLineIndex(
                requestId);

        var line =
            _lines[index];

        if (line.State == completedState &&
            line.ReservationId == reservationId)
        {
            return OrderPlacementInventoryTransition.None;
        }

        if (State is not (
            OrderPlacementState.CompensatingInventory or
            OrderPlacementState.Cancelled))
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Inventory compensation outcome cannot advance process state '{State}'.");
        }

        if (line.State != OrderPlacementLineState.AwaitingRelease ||
            line.ReservationId != reservationId)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory compensation outcome does not match the awaited reservation release.");
        }

        _lines[index] =
            RehydrateLine(
                line,
                completedState,
                reservationId);

        // A cancelled order stays cancelled while its stock comes back; only placement can fail.
        var failPlacement =
            State == OrderPlacementState.CompensatingInventory &&
            _lines.All(
                candidate =>
                    candidate.State is
                        OrderPlacementLineState.Rejected or
                        OrderPlacementLineState.Released or
                        OrderPlacementLineState.Expired);

        if (failPlacement)
        {
            State =
                OrderPlacementState.Failed;
        }

        Touch(
            updatedAtUtc);

        return new OrderPlacementInventoryTransition(
            Changed: true,
            AuthorisePayment: false,
            FailPlacement: failPlacement,
            Array.Empty<OrderPlacementRelease>());
    }

    // Fulfilment accepted a whole-order cancellation, so every reservation held for the order
    // goes back to stock. Replays return no releases.
    public IReadOnlyList<OrderPlacementRelease> BeginCancellation(
        DateTimeOffset updatedAtUtc)
    {
        if (State == OrderPlacementState.Cancelled)
        {
            return Array.Empty<OrderPlacementRelease>();
        }

        if (State != OrderPlacementState.Confirmed)
        {
            throw new OrderCancellationException(
                $"Order placement in state '{State}' cannot be cancelled.");
        }

        if (_lines.Any(line => line.State != OrderPlacementLineState.Reserved))
        {
            throw new OrderCancellationException(
                "Every line of a confirmed order must still hold its reservation to be cancelled.");
        }

        var releases =
            new List<OrderPlacementRelease>();

        for (var lineIndex = 0; lineIndex < _lines.Length; lineIndex++)
        {
            var line =
                _lines[lineIndex];

            var reservationId =
                line.ReservationId ??
                throw new OrderPlacementInventoryOutcomeException(
                    "A reserved placement line is missing its reservation ID.");

            _lines[lineIndex] =
                RehydrateLine(
                    line,
                    OrderPlacementLineState.AwaitingRelease,
                    reservationId);

            releases.Add(
                new OrderPlacementRelease(
                    line.ReservationRequestId,
                    reservationId));
        }

        State =
            OrderPlacementState.Cancelled;

        Touch(
            updatedAtUtc);

        return releases.AsReadOnly();
    }

    private OrderPlacementInventoryTransition BeginInventoryCompensation(
        DateTimeOffset updatedAtUtc)
    {
        State =
            OrderPlacementState.CompensatingInventory;

        var releases =
            new List<OrderPlacementRelease>();

        for (var lineIndex = 0; lineIndex < _lines.Length; lineIndex++)
        {
            var candidate =
                _lines[lineIndex];

            if (candidate.State != OrderPlacementLineState.Reserved)
            {
                continue;
            }

            var reservationId =
                candidate.ReservationId ??
                throw new OrderPlacementInventoryOutcomeException(
                    "A reserved placement line is missing its reservation ID.");

            _lines[lineIndex] = RehydrateLine(
                candidate,
                OrderPlacementLineState.AwaitingRelease,
                reservationId);

            releases.Add(
                new OrderPlacementRelease(
                    candidate.ReservationRequestId,
                    reservationId));
        }

        var failPlacement =
            _lines.All(
                candidate =>
                    candidate.State is
                        OrderPlacementLineState.Rejected or
                        OrderPlacementLineState.Released or
                        OrderPlacementLineState.Expired);

        if (failPlacement)
        {
            State =
                OrderPlacementState.Failed;
        }

        Touch(
            updatedAtUtc);

        return new OrderPlacementInventoryTransition(
            Changed: true,
            AuthorisePayment: false,
            FailPlacement: failPlacement,
            releases.AsReadOnly());
    }

    private void EnsurePaymentAuthorisationRequestMatches(
        Guid requestId)
    {
        if (requestId == Guid.Empty)
        {
            throw new OrderPlacementPaymentOutcomeException(
                "Payment outcome request ID cannot be empty.");
        }

        if (!PaymentAuthorisationRequestId.HasValue ||
            PaymentAuthorisationRequestId.Value != requestId)
        {
            throw new OrderPlacementPaymentOutcomeException(
                $"Payment outcome request '{requestId}' does not match placement '{OrderId.Value}'.");
        }
    }

    private void EnsureAllLinesRemainReserved()
    {
        if (_lines.Any(
                line =>
                    line.State != OrderPlacementLineState.Reserved ||
                    !line.ReservationId.HasValue ||
                    !line.ReservationExpiresAtUtc.HasValue))
        {
            throw new OrderPlacementPaymentOutcomeException(
                "Payment outcome requires every placement line to retain its reservation.");
        }
    }

    private static void EnsureReservationExpiryMatches(
        OrderPlacementLine line,
        DateTimeOffset reservationExpiresAtUtc)
    {
        if (!line.ReservationExpiresAtUtc.HasValue ||
            line.ReservationExpiresAtUtc.Value !=
                reservationExpiresAtUtc)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory reserved outcome conflicts with the persisted reservation expiry.");
        }
    }

    private int FindLineIndex(
        Guid requestId)
    {
        if (requestId == Guid.Empty)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory outcome request ID cannot be empty.");
        }

        var index =
            Array.FindIndex(
                _lines,
                line =>
                    line.ReservationRequestId ==
                    requestId);

        if (index < 0)
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Reservation request '{requestId}' does not belong to placement '{OrderId.Value}'.");
        }

        return index;
    }

    private int FindLineIndex(
        Guid requestId,
        OrderLineId orderLineId,
        string skuCode,
        int quantity)
    {
        if (requestId == Guid.Empty)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory outcome request ID cannot be empty.");
        }

        ArgumentNullException.ThrowIfNull(orderLineId);

        if (string.IsNullOrWhiteSpace(skuCode) ||
            quantity <= 0)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Inventory outcome line identity is invalid.");
        }

        var index =
            Array.FindIndex(
                _lines,
                line =>
                    line.OrderLineId == orderLineId);

        if (index < 0)
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Order line '{orderLineId.Value}' does not belong to placement '{OrderId.Value}'.");
        }

        var existing = _lines[index];

        if (existing.ReservationRequestId != requestId ||
            !string.Equals(
                existing.SkuCode,
                skuCode.Trim(),
                StringComparison.Ordinal) ||
            existing.Quantity != quantity)
        {
            throw new OrderPlacementInventoryOutcomeException(
                $"Inventory outcome does not match placement line '{orderLineId.Value}'.");
        }

        return index;
    }

    private static OrderPlacementLine RehydrateLine(
        OrderPlacementLine line,
        OrderPlacementLineState state,
        Guid? reservationId,
        DateTimeOffset? reservationExpiresAtUtc = null)
    {
        var effectiveExpiresAtUtc =
            reservationId.HasValue
                ? reservationExpiresAtUtc ??
                  line.ReservationExpiresAtUtc
                : null;

        return OrderPlacementLine.Rehydrate(
            line.OrderLineId,
            line.ReservationRequestId,
            line.SkuCode,
            line.Quantity,
            state,
            reservationId,
            effectiveExpiresAtUtc);
    }

    private void Touch(DateTimeOffset updatedAtUtc)
    {
        var normalized =
            updatedAtUtc.ToUniversalTime();

        if (normalized < UpdatedAtUtc)
        {
            throw new OrderPlacementInventoryOutcomeException(
                "Order-placement update time cannot move backwards.");
        }

        UpdatedAtUtc = normalized;
    }
}
