using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;
using Switchyard.Access.Application.DemoSessions;
using Switchyard.Access.Infrastructure.Persistence;
using Switchyard.Api.Access;
using Switchyard.Api.Catalogue;
using Switchyard.Api.Checkout;
using Switchyard.Api.Customer;
using Switchyard.Api.Health;
using Switchyard.Api.Operations;
using Switchyard.Catalogue.Application.Products;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Switchyard.Fulfilment.Application.Operations;
using Switchyard.Fulfilment.Infrastructure.Persistence;
using Switchyard.Api.Ordering;
using Switchyard.Messaging;
using Switchyard.Observability;
using Switchyard.Ordering.Application.Customers;
using Switchyard.Ordering.Application.Operations;
using Switchyard.Ordering.Application.Orders;
using Switchyard.Ordering.Application.Ports;
using Switchyard.Ordering.Infrastructure.Persistence;
using Switchyard.Returns.Application.Operations;
using Switchyard.Returns.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.AddSwitchyardTelemetry("switchyard-api", tracing => tracing.AddAspNetCoreInstrumentation(
    options => options.Filter = context => !context.Request.Path.StartsWithSegments("/health")));

builder.Services.AddOpenApi();
builder.Services.AddHealthChecks()
                .AddCheck<OrderingDatabaseHealthCheck>("ordering-database", tags: HealthCheckTags.Ready)
                .AddCheck<CatalogueDatabaseHealthCheck>("catalogue-database", tags: HealthCheckTags.Ready)
                .AddCheck<AccessDatabaseHealthCheck>("access-database", tags: HealthCheckTags.Ready);

builder.Services.AddOptions<OrderingDatabaseOptions>()
                .Configure<IConfiguration>((options, configuration) =>
                {
                    options.ConnectionString = configuration.GetConnectionString(OrderingDatabaseOptions.ConnectionStringName)
                                               ?? string.Empty;
                })
                .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                          "Connection string 'Ordering' is required.")
                .ValidateOnStart();

builder.Services.AddDbContext<OrderingDbContext>((serviceProvider, options) =>
{
    var databaseOptions = serviceProvider.GetRequiredService<IOptions<OrderingDatabaseOptions>>().Value;

    options.UseNpgsql(databaseOptions.ConnectionString);
});

builder.Services.AddOptions<AccessDatabaseOptions>()
                .Configure<IConfiguration>((options, configuration) =>
                {
                    options.ConnectionString = configuration.GetConnectionString(AccessDatabaseOptions.ConnectionStringName)
                                               ?? string.Empty;
                })
                .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                          "Connection string 'Access' is required.")
                .ValidateOnStart();

builder.Services.AddDbContext<AccessDbContext>((serviceProvider, options) =>
{
    var databaseOptions = serviceProvider.GetRequiredService<IOptions<AccessDatabaseOptions>>().Value;

    options.UseNpgsql(databaseOptions.ConnectionString);
});

builder.Services.AddScoped<IDemoSessionStore, EfDemoSessionStore>();
builder.Services.AddScoped<DemoSessionService>();
builder.Services.AddAuthentication(DemoSessionAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DemoSessionAuthenticationHandler>(
                    DemoSessionAuthenticationHandler.SchemeName, configureOptions: null);
builder.Services.AddAuthorization();
var operationsAccessEnabled = builder.Services.AddOperationsAccess(builder.Configuration, builder.Environment);
builder.Services.AddPublicDemoRateLimits();
builder.Services.AddOptions<DemoOrderStepOptions>().BindConfiguration(DemoOrderStepOptions.SectionName);

builder.Services.AddOptions<CatalogueDatabaseOptions>()
                .Configure<IConfiguration>((options, configuration) =>
                {
                    options.ConnectionString = configuration.GetConnectionString(CatalogueDatabaseOptions.ConnectionStringName)
                                               ?? string.Empty;
                })
                .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                          "Connection string 'Catalogue' is required.")
                .ValidateOnStart();

builder.Services.AddDbContext<CatalogueDbContext>((serviceProvider, options) =>
{
    var databaseOptions = serviceProvider.GetRequiredService<IOptions<CatalogueDatabaseOptions>>().Value;

    options.UseNpgsql(databaseOptions.ConnectionString);
});

// Customer order pages read Fulfilment for shipment progress, so its connection string is
// required everywhere.
builder.Services.AddOptions<FulfilmentDatabaseOptions>()
                .Configure<IConfiguration>((options, configuration) =>
                {
                    options.ConnectionString = configuration.GetConnectionString(FulfilmentDatabaseOptions.ConnectionStringName)
                                               ?? string.Empty;
                })
                .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                          "Connection string 'Fulfilment' is required.")
                .ValidateOnStart();

builder.Services.AddDbContext<FulfilmentDbContext>((serviceProvider, options) =>
{
    var databaseOptions = serviceProvider.GetRequiredService<IOptions<FulfilmentDatabaseOptions>>().Value;

    options.UseNpgsql(databaseOptions.ConnectionString);
});

// Customer order pages show returns and accept return requests, so Returns is required everywhere too.
builder.Services.AddOptions<ReturnsDatabaseOptions>()
                .Configure<IConfiguration>((options, configuration) =>
                {
                    options.ConnectionString = configuration.GetConnectionString(ReturnsDatabaseOptions.ConnectionStringName)
                                               ?? string.Empty;
                })
                .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                          "Connection string 'Returns' is required.")
                .ValidateOnStart();

builder.Services.AddDbContext<ReturnsDbContext>((serviceProvider, options) =>
{
    var databaseOptions = serviceProvider.GetRequiredService<IOptions<ReturnsDatabaseOptions>>().Value;

    options.UseNpgsql(databaseOptions.ConnectionString);
});

builder.Services.AddScoped<IOrderRepository, EfOrderRepository>();
builder.Services.AddScoped<IOrderRequestRepository, EfOrderRequestRepository>();
builder.Services.AddScoped<IOrderPlacementProcessRepository, EfOrderPlacementProcessRepository>();
builder.Services.AddScoped<IOrderingUnitOfWork, EfOrderingUnitOfWork>();
builder.Services.AddScoped<IOutboxWriter, EfOrderingOutboxStore>();
builder.Services.AddScoped<IOrderNumberGenerator, PostgresOrderNumberGenerator>();
builder.Services.AddScoped<CreatePendingOrderHandler>();
builder.Services.AddScoped<GetOrderHandler>();
builder.Services.AddScoped<ICatalogueProductQueries, EfCatalogueProductQueries>();
builder.Services.AddScoped<ICustomerOrderQueries, EfCustomerOrderQueries>();
builder.Services.AddScoped<IOperationsOrderQueries, EfOperationsOrderQueries>();
builder.Services.AddScoped<IOperationsFulfilmentQueries, EfOperationsFulfilmentQueries>();
builder.Services.AddScoped<IOperationsReturnsQueries, EfOperationsReturnsQueries>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/", () => Results.Ok(new
{
    service = "Switchyard.Api",
    status = "reliable-messaging",
    version = "0.5.0-dev"
}));

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapDemoSessionEndpoints();
app.MapCatalogueEndpoints();
app.MapCheckoutEndpoints();
app.MapCustomerOrderEndpoints();

if (app.Services.GetRequiredService<IOptions<DemoOrderStepOptions>>().Value.Enabled)
{
    app.MapDemoOrderStepEndpoints();
}

// Without a way to authenticate operators the operations endpoints do not exist.
if (operationsAccessEnabled)
{
    app.MapOperationsOrderEndpoints();
    app.MapFulfilmentActionEndpoints();
    app.MapReturnActionEndpoints();
}

// Only mapped for local development: client-priced order creation trusts the caller's prices, and
// the unscoped order read has no ownership check.
if (app.Environment.IsDevelopment())
{
    app.MapClientPricedOrderCreation();
    app.MapOrderingEndpoints();
}

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = WriteHealthResponseAsync
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResponseWriter = WriteHealthResponseAsync
});

app.Run();

static Task WriteHealthResponseAsync(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json";

    return context.Response.WriteAsync(JsonSerializer.Serialize(new
    {
        status = report.Status.ToString().ToLowerInvariant()
    }));
}

internal static class HealthCheckTags
{
    internal static readonly string[] Ready = ["ready"];
}

public partial class Program;
