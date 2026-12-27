using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Switchyard.Messaging.ServiceBus;
using Switchyard.Observability;
using Xunit;

namespace Switchyard.Messaging.Tests;

public sealed class MessagingTelemetryTests
{
    private const string Origin = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

    [Fact]
    public async Task OneTraceFollowsAMessageFromItsOutboxToItsConsumer()
    {
        using var spans = new SpanRecorder();
        var sender = new RecordingSender();
        var message = CreateMessage("test.followed.v1", Origin);

        await DispatchAsync(message, sender);

        string? seenByConsumer = null;
        await ProcessAsync(Deliver(sender.Sent!), () => seenByConsumer = MessagingTelemetry.CurrentTraceParent);

        var publish = spans.Single("publish test.followed.v1");
        var process = spans.Single("process test.followed.v1");

        Assert.Equal("0af7651916cd43dd8448eb211c80319c", publish.TraceId.ToHexString());
        Assert.Equal("b7ad6b7169203331", publish.ParentSpanId.ToHexString());
        Assert.Equal(ActivityKind.Producer, publish.Kind);
        Assert.Equal(publish.TraceId, process.TraceId);
        Assert.Equal(publish.SpanId, process.ParentSpanId);
        Assert.Equal(ActivityKind.Consumer, process.Kind);
        Assert.Equal(message.CorrelationId.ToString("D"), process.GetTagItem("messaging.message.conversation_id"));
        // Whatever the consumer writes to its own outbox carries the trace on.
        Assert.Equal(process.Id, seenByConsumer);
    }

    [Fact]
    public async Task FailuresAreMarkedWithoutTheExceptionMessage()
    {
        using var spans = new SpanRecorder();

        await DispatchAsync(CreateMessage("test.unsent.v1"), new RecordingSender { Fails = true });
        await ProcessAsync(
            Deliver(ToServiceBus(CreateMessage("test.unhandled.v1"))),
            () => throw new InvalidOperationException("secret"));

        foreach (var span in new[] { spans.Single("publish test.unsent.v1"), spans.Single("process test.unhandled.v1") })
        {
            Assert.Equal(ActivityStatusCode.Error, span.Status);
            Assert.Equal("System.InvalidOperationException", span.GetTagItem("error.type"));
            Assert.Null(span.StatusDescription);
            Assert.Empty(span.Events);
        }
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData(42)]
    public async Task ABadTraceParentNeverStopsAMessage(object traceParent)
    {
        using var spans = new SpanRecorder();
        var type = $"test.bad-trace-{traceParent}.v1";
        var sent = ToServiceBus(CreateMessage(type));
        sent.ApplicationProperties["traceparent"] = traceParent;

        var receiver = await ProcessAsync(Deliver(sent), () => { });

        Assert.Equal(1, receiver.Completed);
        Assert.Equal(default, spans.Single($"process {type}").ParentSpanId);
    }

    [Fact]
    public async Task MetricsAreCountedByBoundedDimensionsOnly()
    {
        var measurements = new List<(string Name, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meter) =>
            {
                if (instrument.Meter.Name == MessagingTelemetry.SourceName)
                {
                    meter.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => Add(instrument, tags));
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Add(instrument, tags));
        listener.Start();

        await DispatchAsync(CreateMessage("test.metered.v1"), new RecordingSender());
        await DispatchAsync(CreateMessage("test.metered.v1"), new RecordingSender { Fails = true });
        await ProcessAsync(Deliver(ToServiceBus(CreateMessage("test.metered.v1"))), () => { });
        await ProcessAsync(
            Deliver(ToServiceBus(CreateMessage("test.metered-unknown.v1"))),
            () => throw new UnsupportedIntegrationMessageException("test.metered-unknown.v1"));

        // Other test classes record to the same meter while this runs.
        List<(string Name, Dictionary<string, object?> Tags)> mine;
        lock (measurements)
        {
            mine = measurements.Where(item => (string?)item.Tags["switchyard.message.type"] == "test.metered.v1").ToList();

            Assert.DoesNotContain(
                measurements, item => (string?)item.Tags["switchyard.message.type"] == "test.metered-unknown.v1");
            Assert.All(measurements, item => Assert.Subset(
                new HashSet<string>
                {
                    "switchyard.message.type", "switchyard.outcome", "messaging.destination.subscription.name"
                },
                item.Tags.Keys.ToHashSet()));
        }

        Assert.Equal(
            ["published", "failed"],
            mine.Where(item => item.Name == "switchyard.outbox.attempts").Select(item => item.Tags["switchyard.outcome"]));
        Assert.Single(mine, item => item.Name == "switchyard.outbox.delay");
        Assert.Equal(
            "completed",
            Assert.Single(mine, item => item.Name == "switchyard.message.consume.duration").Tags["switchyard.outcome"]);

        void Add(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var copy = new Dictionary<string, object?>(tags.ToArray());

            lock (measurements)
            {
                measurements.Add((instrument.Name, copy));
            }
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("http://localhost:4317", true)]
    public void TelemetryIsOnlySetUpWhenAnEndpointIsConfigured(string? endpoint, bool enabled)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration[SwitchyardTelemetry.EndpointSetting] = endpoint;

        builder.AddSwitchyardTelemetry("test");

        using var host = builder.Build();
        Assert.Equal(enabled, host.Services.GetService<TracerProvider>() is not null);
        Assert.Equal(enabled, host.Services.GetService<MeterProvider>() is not null);
    }

    [Theory]
    [InlineData(ActivityKind.Client, SamplingDecision.Drop)]
    [InlineData(ActivityKind.Server, SamplingDecision.RecordAndSample)]
    [InlineData(ActivityKind.Producer, SamplingDecision.RecordAndSample)]
    [InlineData(ActivityKind.Consumer, SamplingDecision.RecordAndSample)]
    public void OnlyDatabasePollingIsLeftOutOfNewTraces(ActivityKind kind, SamplingDecision expected)
    {
        var parameters = new SamplingParameters(default, ActivityTraceId.CreateRandom(), "span", kind);

        Assert.Equal(expected, new RootSpanSampler().ShouldSample(parameters).Decision);
    }

    private static IntegrationMessageEnvelope CreateMessage(string type, string? traceParent = null) =>
        new(Guid.NewGuid(), type, "{}", DateTimeOffset.UtcNow, Guid.NewGuid(), null) { TraceParent = traceParent };

    private static Task<OutboxDispatchResult> DispatchAsync(IntegrationMessageEnvelope message, ServiceBusSender sender) =>
        new OutboxDispatcher(
                new SingleMessageStore(new ClaimedOutboxMessage(message, Guid.NewGuid(), 1)),
                new ServiceBusMessageTransport(sender),
                TimeProvider.System,
                new OutboxDispatchOptions(1, TimeSpan.FromMinutes(1), TimeSpan.Zero))
            .DispatchBatchAsync(TestContext.Current.CancellationToken);

    private static async Task<RecordingReceiver> ProcessAsync(ServiceBusReceivedMessage message, Action handle)
    {
        var receiver = new RecordingReceiver();
        var processor = new ServiceBusInboundMessageProcessor(
            new ActionConsumer(handle),
            new ServiceBusReceiveOptions("test", retryBaseDelay: TimeSpan.Zero),
            TimeProvider.System,
            NullLogger<ServiceBusInboundMessageProcessor>.Instance);

        await processor.ProcessAsync(
            new ProcessMessageEventArgs(message, receiver, "test", TestContext.Current.CancellationToken));

        return receiver;
    }

    private static ServiceBusMessage ToServiceBus(IntegrationMessageEnvelope message) =>
        new(message.PayloadJson)
        {
            MessageId = message.MessageId.ToString("D"),
            CorrelationId = message.CorrelationId.ToString("D"),
            Subject = message.MessageType,
            ContentType = "application/json",
            ApplicationProperties = { ["occurredAtUtc"] = message.OccurredAtUtc.ToString("O") }
        };

    private static ServiceBusReceivedMessage Deliver(ServiceBusMessage sent) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: sent.Body, messageId: sent.MessageId, correlationId: sent.CorrelationId, subject: sent.Subject,
            contentType: sent.ContentType, properties: sent.ApplicationProperties, deliveryCount: 1);

    private sealed class SpanRecorder : IDisposable
    {
        private readonly List<Activity> _stopped = [];
        private readonly ActivityListener _listener;

        public SpanRecorder()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == MessagingTelemetry.SourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    lock (_stopped)
                    {
                        _stopped.Add(activity);
                    }
                }
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public Activity Single(string name)
        {
            lock (_stopped)
            {
                return Assert.Single(_stopped, activity => activity.OperationName == name);
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class SingleMessageStore(ClaimedOutboxMessage claimed) : IOutboxStore
    {
        public Task AddAsync(IntegrationMessageEnvelope message, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<ClaimedOutboxMessage>> ClaimPendingAsync(
            int batchSize, DateTimeOffset nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ClaimedOutboxMessage>>([claimed]);

        public Task MarkPublishedAsync(
            Guid messageId, Guid lockToken, DateTimeOffset publishedAtUtc, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task MarkFailedAsync(
            Guid messageId, Guid lockToken, DateTimeOffset failedAtUtc, DateTimeOffset nextAttemptAtUtc,
            string failureKind, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class ActionConsumer(Action handle) : IIntegrationMessageConsumer
    {
        public Task ConsumeAsync(IntegrationMessageEnvelope message, CancellationToken cancellationToken)
        {
            handle();

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSender : ServiceBusSender
    {
        public bool Fails { get; init; }

        public ServiceBusMessage? Sent { get; private set; }

        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            Sent = message;

            return Fails ? throw new InvalidOperationException("secret") : Task.CompletedTask;
        }
    }

    private sealed class RecordingReceiver : ServiceBusReceiver
    {
        public int Completed { get; private set; }

        public override Task CompleteMessageAsync(
            ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            Completed++;

            return Task.CompletedTask;
        }

        public override Task AbandonMessageAsync(
            ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify = null,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public override Task DeadLetterMessageAsync(
            ServiceBusReceivedMessage message, string deadLetterReason, string? deadLetterErrorDescription = null,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
