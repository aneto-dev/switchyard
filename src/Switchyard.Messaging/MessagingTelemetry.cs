using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Switchyard.Messaging;

// Spans and metrics for messages leaving an outbox and arriving at a consumer (ADR-0006). IDs go on
// spans only: metric dimensions stay limited to message types, subscriptions and outcomes.
public static class MessagingTelemetry
{
    public const string SourceName = "Switchyard.Messaging";

    private const string MessageTypeTag = "switchyard.message.type";
    private const string OutcomeTag = "switchyard.outcome";
    private const string SubscriptionTag = "messaging.destination.subscription.name";

    private static readonly ActivitySource Source = new(SourceName);
    private static readonly Meter Meter = new(SourceName);

    private static readonly Counter<long> OutboxAttempts = Meter.CreateCounter<long>(
        "switchyard.outbox.attempts", "{attempt}", "Attempts to publish an outbox message.");

    private static readonly Histogram<double> OutboxDelay = Meter.CreateHistogram(
        "switchyard.outbox.delay", "s", "Time from a message being written to it being published.",
        advice: new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = [0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 300, 900, 3600]
        });

    private static readonly Histogram<double> ConsumeDuration = Meter.CreateHistogram(
        "switchyard.message.consume.duration", "s", "Time a consumer took to handle a message.",
        advice: new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30]
        });

    // The W3C traceparent to store with a message, so its later steps join the work that caused it.
    public static string? CurrentTraceParent =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;

    public static Activity? StartPublish(ClaimedOutboxMessage claimed)
    {
        ArgumentNullException.ThrowIfNull(claimed);

        var activity = Start("publish", ActivityKind.Producer, claimed.Message);
        activity?.SetTag("switchyard.outbox.attempt", claimed.DeliveryAttemptCount);

        return activity;
    }

    public static void RecordPublished(IntegrationMessageEnvelope message, DateTimeOffset publishedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(message);

        var type = new KeyValuePair<string, object?>(MessageTypeTag, message.MessageType);

        OutboxAttempts.Add(1, type, new(OutcomeTag, "published"));
        OutboxDelay.Record(Math.Max(0, (publishedAtUtc - message.OccurredAtUtc).TotalSeconds), type);
    }

    public static void RecordPublishFailed(
        Activity? activity, IntegrationMessageEnvelope message, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(message);

        SetFailed(activity, exception);
        OutboxAttempts.Add(1, new(MessageTypeTag, message.MessageType), new(OutcomeTag, "failed"));
    }

    public static Activity? StartConsume(IntegrationMessageEnvelope message, string subscription, int deliveryCount)
    {
        var activity = Start("process", ActivityKind.Consumer, message);
        activity?.SetTag(SubscriptionTag, subscription);
        activity?.SetTag("switchyard.message.delivery_count", deliveryCount);

        return activity;
    }

    public static void RecordConsumed(
        Activity? activity, IntegrationMessageEnvelope message, string subscription, TimeSpan duration, Exception? exception)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Closed here so that settlement and the wait before a retry do not count as processing.
        activity?.SetEndTime(activity.StartTimeUtc + duration);

        if (exception is not null)
        {
            SetFailed(activity, exception);
        }

        ConsumeDuration.Record(
            duration.TotalSeconds,
            // A type nobody supports is whatever the sender wrote, so it is not a safe dimension.
            new(MessageTypeTag, exception is UnsupportedIntegrationMessageException ? "unsupported" : message.MessageType),
            new(SubscriptionTag, subscription),
            new(OutcomeTag, exception switch
            {
                null => "completed",
                UnsupportedIntegrationMessageException or InboxMessageConflictException
                    or NonRetryableIntegrationMessageException => "dead_lettered",
                _ => "retried"
            }));
    }

    private static Activity? Start(string operation, ActivityKind kind, IntegrationMessageEnvelope message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // A missing or malformed traceparent starts a new trace; it never affects the message.
        _ = ActivityContext.TryParse(message.TraceParent, traceState: null, isRemote: true, out var parent);

        var activity = Source.StartActivity($"{operation} {message.MessageType}", kind, parent);
        activity?.SetTag("messaging.operation.name", operation);
        activity?.SetTag("messaging.message.id", message.MessageId.ToString("D"));
        activity?.SetTag("messaging.message.conversation_id", message.CorrelationId.ToString("D"));
        activity?.SetTag(MessageTypeTag, message.MessageType);

        return activity;
    }

    // The exception message can carry data, so only its type is recorded.
    private static void SetFailed(Activity? activity, Exception exception)
    {
        activity?.SetTag("error.type", exception.GetType().FullName);
        activity?.SetStatus(ActivityStatusCode.Error);
    }
}
