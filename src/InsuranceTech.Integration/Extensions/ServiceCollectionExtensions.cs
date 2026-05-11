using InsuranceTech.Integration.Configuration;
using InsuranceTech.Integration.Http;
using InsuranceTech.Integration.Idempotency;
using InsuranceTech.Integration.Resilience;
using InsuranceTech.Integration.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using StackExchange.Redis;

namespace InsuranceTech.Integration.Extensions;

/// <summary>
/// DI registration extension for the Integration Framework.
///
/// Usage in Program.cs (or Startup.cs):
///
///   builder.Services.AddIntegrationFramework(builder.Configuration);
///
/// This single call registers:
/// - IntegrationOptions bound to "Integration" config section
/// - IResilientHttpClient (ResilientHttpClient)
/// - IIdempotencyStore (RedisIdempotencyStore)
/// - ResiliencePipelineFactory
/// - Named HttpClients (one per configured dependency, for IHttpClientFactory)
/// - OpenTelemetry tracing and metrics
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIntegrationFramework(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ── 1. Bind configuration ────────────────────────────────────────────────
        services.Configure<IntegrationOptions>(
            configuration.GetSection(IntegrationOptions.SectionName));

        // ── 2. Resilience pipeline factory ───────────────────────────────────────
        services.AddSingleton<ResiliencePipelineFactory>();

        // ── 3. Named HttpClients (one per dependency, for IHttpClientFactory) ────
        // We register a named client per dependency so that HttpClient settings
        // (base address, default headers) are isolated per dependency.
        var integrationOptions = configuration
            .GetSection(IntegrationOptions.SectionName)
            .Get<IntegrationOptions>() ?? new IntegrationOptions();

        foreach (var (name, depOptions) in integrationOptions.Dependencies)
        {
            services.AddHttpClient(name, client =>
            {
                if (!string.IsNullOrWhiteSpace(depOptions.BaseUrl))
                    client.BaseAddress = new Uri(depOptions.BaseUrl);

                // Default headers propagated on all requests to this dependency.
                client.DefaultRequestHeaders.Add("X-Source", "InsuranceTech-Integration");
            });
        }

        // ── 4. Redis (idempotency store) ─────────────────────────────────────────
        var redisConnectionString = configuration.GetConnectionString("Redis")
            ?? throw new InvalidOperationException(
                "Redis connection string 'ConnectionStrings:Redis' is required for the Integration Framework.");

        services.AddSingleton<IConnectionMultiplexer>(
            _ => ConnectionMultiplexer.Connect(redisConnectionString));

        services.AddSingleton<IIdempotencyStore, RedisIdempotencyStore>();

        // ── 5. Core resilient client ─────────────────────────────────────────────
        services.AddSingleton<IResilientHttpClient, ResilientHttpClient>();

        // ── 6. OpenTelemetry ─────────────────────────────────────────────────────
        var serviceName = configuration["Observability:ServiceName"] ?? "InsuranceTech.Service";
        var serviceVersion = configuration["Observability:ServiceVersion"] ?? "1.0.0";
        var otlpEndpoint = configuration["Observability:OtlpEndpoint"]
            ?? "http://localhost:4317";

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, serviceVersion: serviceVersion)
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = configuration["ASPNETCORE_ENVIRONMENT"] ?? "Production",
                    ["service.namespace"] = "InsuranceTech"
                }))
            .WithTracing(tracing => tracing
                .AddSource(IntegrationTelemetry.ActivitySourceName)
                // Auto-instrument outbound HttpClient calls (propagates traceparent header)
                .AddHttpClientInstrumentation(opts =>
                {
                    opts.RecordException = true;
                    // Filter out health check calls to avoid noise
                    opts.FilterHttpRequestMessage = req =>
                        !req.RequestUri?.PathAndQuery.Contains("/health") ?? true;
                })
                .AddAspNetCoreInstrumentation()
                // Export to Azure Application Insights via OTLP or directly
                .AddOtlpExporter(opts => opts.Endpoint = new Uri(otlpEndpoint)))
            .WithMetrics(metrics => metrics
                .AddMeter(IntegrationTelemetry.MeterName)
                .AddHttpClientInstrumentation()
                .AddAspNetCoreInstrumentation()
                .AddOtlpExporter(opts => opts.Endpoint = new Uri(otlpEndpoint)));

        return services;
    }
}
