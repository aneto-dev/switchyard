using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Switchyard.Messaging;

namespace Switchyard.Observability;

// Traces, metrics and logs for the API and Worker (ADR-0006), sent to an OTLP endpoint. Telemetry is
// off unless one is configured, and the exporter works in the background, so a slow or missing
// collector cannot fail business work.
public static class SwitchyardTelemetry
{
    // The standard OpenTelemetry variable. The exporter reads its headers and protocol the same way.
    public const string EndpointSetting = "OTEL_EXPORTER_OTLP_ENDPOINT";

    public static IHostApplicationBuilder AddSwitchyardTelemetry(
        this IHostApplicationBuilder builder, string serviceName, Action<TracerProviderBuilder>? configureTracing = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        if (string.IsNullOrWhiteSpace(builder.Configuration[EndpointSetting]))
        {
            return builder;
        }

        builder.Services.AddOpenTelemetry()
                        .ConfigureResource(resource => resource.AddService(serviceName, serviceNamespace: "switchyard"))
                        .WithTracing(tracing =>
                        {
                            tracing.SetSampler(new ParentBasedSampler(new RootSpanSampler()))
                                   .AddSource(MessagingTelemetry.SourceName)
                                   .AddSource("Npgsql");
                            configureTracing?.Invoke(tracing);
                        })
                        .WithMetrics(metrics => metrics.AddMeter(
                            MessagingTelemetry.SourceName,
                            "Microsoft.AspNetCore.Hosting",
                            "Microsoft.AspNetCore.RateLimiting",
                            "Npgsql",
                            "System.Runtime"))
                        .WithLogging(configureBuilder: null, options => options.IncludeFormattedMessage = true)
                        .UseOtlpExporter();

        // The Worker polls several times a second, and EF logs every one of those queries.
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.EntityFrameworkCore", LogLevel.Warning);

        return builder;
    }
}
