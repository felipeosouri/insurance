using System.Text;
using System.Text.Json;
using InsuranceTech.DemoService;
using InsuranceTech.Integration.Extensions;
using InsuranceTech.Integration.Http;
using Polly.CircuitBreaker;
using Polly.Timeout;

// ═══════════════════════════════════════════════════════════════════════════════
// InsuranceTech Demo Service
// Demonstrates the Integration Framework (Section B) under failure conditions.
//
// This service simulates the Quote Service calling a flakey Actuarial Pricing API.
// Run with: dotnet run
// Swagger:  http://localhost:5000/swagger
//
// Pre-requisite: Redis running on localhost:6379
//   docker run -p 6379:6379 redis:7
// ═══════════════════════════════════════════════════════════════════════════════

var builder = WebApplication.CreateBuilder(args);

// ── Register Integration Framework (single call — all resilience + OTel + Redis) ──
builder.Services.AddIntegrationFramework(builder.Configuration);

// ── Swagger for easy demo testing ──────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new()
    {
        Title = "InsuranceTech Demo Service",
        Version = "v1",
        Description = "Demonstrates the Integration Framework resilience patterns " +
                      "(retry, circuit breaker, timeout, bulkhead, idempotency)."
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

// ── Register the flakey upstream simulation ────────────────────────────────────
app.MapFlakeyActuarialEndpoints();

// ═══════════════════════════════════════════════════════════════════════════════
// ENDPOINT: POST /quotes
//
// Calls the FlakeyActuarialService through the Integration Framework.
// Demonstrates: retry, circuit breaker, timeout, idempotency.
//
// Example request:
//   POST /quotes
//   Idempotency-Key: my-unique-key-001
//   { "productCode": "AUTO-MX-001", "countryCode": "MX",
//     "sumInsured": 500000, "currency": "MXN" }
// ═══════════════════════════════════════════════════════════════════════════════
app.MapPost("/quotes", async (
    QuoteRequest quoteRequest,
    IResilientHttpClient resilientClient,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    // Extract idempotency key from header (APIM injects this in production)
    var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault();

    logger.LogInformation(
        "Quote request received. Product={Product} Country={Country} SumInsured={SumInsured} IdempotencyKey={Key}",
        quoteRequest.ProductCode,
        quoteRequest.CountryCode,
        quoteRequest.SumInsured,
        idempotencyKey ?? "(none)");

    // Build the request to the actuarial API
    var pricingRequest = new PricingRequest(
        ProductCode: quoteRequest.ProductCode,
        CountryCode: quoteRequest.CountryCode,
        SumInsured: quoteRequest.SumInsured,
        Currency: quoteRequest.Currency ?? "USD",
        RiskFactors: quoteRequest.RiskFactors ?? new());

    var httpRequest = new HttpRequestMessage(HttpMethod.Post, "/actuarial/pricing")
    {
        Content = new StringContent(
            JsonSerializer.Serialize(pricingRequest),
            Encoding.UTF8,
            "application/json")
    };

    try
    {
        // ── Call through Integration Framework ──────────────────────────────────
        // This single call applies:
        //   - Bulkhead (max 10 concurrent calls to ActuarialApi)
        //   - Circuit Breaker (opens at 50% failure rate)
        //   - Timeout (5 seconds per attempt)
        //   - Retry (up to 3 attempts with exponential backoff + jitter)
        //   - Idempotency (if key provided, returns cached response on duplicate)
        //   - OpenTelemetry span with traceparent propagation
        var response = await resilientClient.SendAsync(new ResilientRequest
        {
            DependencyName = "ActuarialApi",
            HttpRequest    = httpRequest,
            IdempotencyKey = idempotencyKey
        });

        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning(
                "ActuarialApi returned non-success after all retries. StatusCode={StatusCode}",
                (int)response.StatusCode);

            return Results.Problem(
                detail: $"Pricing service returned {(int)response.StatusCode}. Please retry later.",
                statusCode: 502,
                title: "Upstream pricing service error");
        }

        var pricing = await response.Content.ReadFromJsonAsync<PricingResponse>();

        // Add replay header so the client knows if this was a cached response
        var isReplay = response.Headers.TryGetValues("X-Idempotent-Replay", out _);

        return Results.Ok(new QuoteResponse(
            QuoteId: pricing!.QuoteId,
            AnnualPremium: pricing.AnnualPremium,
            Currency: pricing.Currency,
            ValidUntil: pricing.ValidUntil,
            IdempotentReplay: isReplay));
    }
    catch (BrokenCircuitException ex)
    {
        // ── Circuit is OPEN: fail fast, do not wait ─────────────────────────────
        // This is the desired behavior — the client gets a fast 503 instead of
        // waiting for timeouts when the actuarial service is known to be down.
        logger.LogError(ex,
            "Circuit OPEN for ActuarialApi. Returning degraded response.");

        return Results.Problem(
            detail: "The pricing service is currently unavailable. Our system detected repeated failures " +
                    "and has temporarily suspended calls to protect overall system stability. " +
                    "Please retry in 30 seconds.",
            statusCode: 503,
            title: "Pricing service circuit open",
            extensions: new Dictionary<string, object?>
            {
                ["retryAfterSeconds"] = 30,
                ["circuitState"] = "Open"
            });
    }
    catch (TimeoutRejectedException ex)
    {
        // ── All retry attempts timed out ────────────────────────────────────────
        logger.LogError(ex,
            "All retry attempts timed out for ActuarialApi.");

        return Results.Problem(
            detail: "The pricing service did not respond within the allowed time after multiple attempts.",
            statusCode: 503,
            title: "Pricing service timeout");
    }
})
.WithName("CreateQuote")
.WithSummary("Request a premium quote (demonstrates Integration Framework resilience)")
.Produces<QuoteResponse>(200)
.ProducesProblem(502)
.ProducesProblem(503);

// ═══════════════════════════════════════════════════════════════════════════════
// ENDPOINT: GET /health
// ═══════════════════════════════════════════════════════════════════════════════
app.MapGet("/health", () => Results.Ok(new
{
    Status = "Healthy",
    Timestamp = DateTimeOffset.UtcNow,
    Service = "InsuranceTech.DemoService"
}))
.WithName("HealthCheck")
.ExcludeFromDescription();

// ═══════════════════════════════════════════════════════════════════════════════
// ENDPOINT: GET /failure-mode
// Changes the failure mode at runtime for demo purposes.
// ═══════════════════════════════════════════════════════════════════════════════
app.MapGet("/failure-mode/{mode}", (string mode, IConfiguration config) =>
{
    var validModes = new[] { "Healthy", "RandomFailure", "LatencySpike", "Degraded" };
    if (!validModes.Contains(mode))
    {
        return Results.BadRequest(new { error = $"Valid modes: {string.Join(", ", validModes)}" });
    }

    // Note: In production this would be Azure App Configuration with feature flags.
    // For demo, we acknowledge it here but actual config mutation requires a restart.
    return Results.Ok(new
    {
        Message = $"To change failure mode, update DemoService:FailureMode to '{mode}' in appsettings.json and restart.",
        ValidModes = validModes,
        CurrentMode = config["DemoService:FailureMode"] ?? "Healthy"
    });
})
.WithName("FailureModeInfo")
.WithSummary("Get information about available failure modes for the demo");

app.Run();

// ── DTOs ────────────────────────────────────────────────────────────────────────
public record QuoteRequest(
    string ProductCode,
    string CountryCode,
    decimal SumInsured,
    string? Currency,
    Dictionary<string, string>? RiskFactors);

public record QuoteResponse(
    string QuoteId,
    decimal AnnualPremium,
    string Currency,
    DateTimeOffset ValidUntil,
    bool IdempotentReplay);
