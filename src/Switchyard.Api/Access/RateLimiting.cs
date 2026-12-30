using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Switchyard.Api.Access;

// Cost bounds for the public demo (ADR-0005). Limits are per client address for session creation
// and per session for checkout, return requests, cancellations and demo order steps, and are configurable so tests can exercise them.
public sealed class PublicDemoRateLimitOptions
{
    public const string SectionName = "RateLimits";

    public int DemoSessionsPerMinute { get; set; } = 10;

    public int CheckoutsPerMinute { get; set; } = 20;

    public int ReturnRequestsPerMinute { get; set; } = 10;

    public int CancellationsPerMinute { get; set; } = 10;

    public int DemoOrderStepsPerMinute { get; set; } = 20;
}

public static class RateLimiting
{
    public const string CheckoutPolicy = "checkout";
    public const string ReturnRequestPolicy = "return-request";
    public const string CancellationPolicy = "order-cancellation";
    public const string DemoOrderStepPolicy = "demo-order-step";

    public static IServiceCollection AddPublicDemoRateLimits(this IServiceCollection services)
    {
        services.AddOptions<PublicDemoRateLimitOptions>()
                .BindConfiguration(PublicDemoRateLimitOptions.SectionName)
                .Validate(options => options.DemoSessionsPerMinute > 0 && options.CheckoutsPerMinute > 0 &&
                                     options.ReturnRequestsPerMinute > 0 && options.CancellationsPerMinute > 0 &&
                                     options.DemoOrderStepsPerMinute > 0,
                          "Rate limits must be positive.")
                .ValidateOnStart();

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(DemoSessionEndpoints.CreateRateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => Window(Limits(context).DemoSessionsPerMinute)));

            options.AddPolicy(CheckoutPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                    _ => Window(Limits(context).CheckoutsPerMinute)));

            options.AddPolicy(ReturnRequestPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                    _ => Window(Limits(context).ReturnRequestsPerMinute)));

            options.AddPolicy(CancellationPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                    _ => Window(Limits(context).CancellationsPerMinute)));

            options.AddPolicy(DemoOrderStepPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirstValue(DemoSessionAuthenticationHandler.OwnerClaimType)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                    _ => Window(Limits(context).DemoOrderStepsPerMinute)));
        });
    }

    private static PublicDemoRateLimitOptions Limits(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<PublicDemoRateLimitOptions>>().Value;

    private static FixedWindowRateLimiterOptions Window(int permitsPerMinute) => new()
    {
        PermitLimit = permitsPerMinute,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0
    };
}
