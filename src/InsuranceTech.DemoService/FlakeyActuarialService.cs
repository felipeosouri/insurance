namespace InsuranceTech.DemoService;

/// <summary>
/// Simulates an unreliable external Actuarial Pricing API.
///
/// This is the "upstream service" referenced in Section C of the assessment.
/// It exposes a single endpoint: POST /actuarial/pricing
///
/// Failure modes are controlled by the DemoService:FailureMode configuration key:
///
///   "Healthy"        — Always returns 200 (baseline, verifies happy path)
///   "RandomFailure"  — 40% chance of HTTP 500 per request (tests retry + backoff)
///   "LatencySpike"   — 30% chance of 12-second delay (tests timeout)
///   "Degraded"       — 60% failure rate sustained (tests circuit breaker opening)
///
/// In production, this would be a real third-party actuarial engine (e.g., Guidewire,
/// Earnix) that experiences exactly these failure patterns during peak load or deployments.
/// </summary>
public static class FlakeyActuarialService
{
    private static readonly Random Rng = new();

    /// <summary>
    /// Registers the flakey upstream simulation endpoints.
    /// Mounted on the same service for demo simplicity — in production this
    /// would be a separate service.
    /// </summary>
    public static void MapFlakeyActuarialEndpoints(this WebApplication app)
    {
        app.MapPost("/actuarial/pricing", async (
            PricingRequest request,
            IConfiguration config,
            ILogger<Program> logger) =>
        {
            var failureMode = config["DemoService:FailureMode"] ?? "Healthy";
            logger.LogDebug("FlakeyActuarialService received request. FailureMode={FailureMode}", failureMode);

            switch (failureMode)
            {
                case "RandomFailure":
                    if (Rng.NextDouble() < 0.40)
                    {
                        logger.LogWarning("FlakeyActuarialService: simulating HTTP 500 (RandomFailure mode).");
                        return Results.StatusCode(500);
                    }
                    break;

                case "LatencySpike":
                    if (Rng.NextDouble() < 0.30)
                    {
                        logger.LogWarning("FlakeyActuarialService: simulating 12-second latency spike.");
                        // This will trigger the 5-second timeout in the Integration Framework.
                        await Task.Delay(TimeSpan.FromSeconds(12));
                    }
                    break;

                case "Degraded":
                    if (Rng.NextDouble() < 0.60)
                    {
                        logger.LogWarning("FlakeyActuarialService: simulating HTTP 500 (Degraded mode — 60% failure).");
                        return Results.StatusCode(500);
                    }
                    break;

                case "Healthy":
                default:
                    // Simulate realistic processing time (50–200ms)
                    await Task.Delay(Rng.Next(50, 200));
                    break;
            }

            // Success response — computed premium
            var premium = Math.Round(request.SumInsured * 0.015m * (1 + (decimal)Rng.NextDouble() * 0.1m), 2);

            return Results.Ok(new PricingResponse
            {
                QuoteId = $"Q-{Guid.NewGuid():N}"[..12].ToUpperInvariant(),
                AnnualPremium = premium,
                Currency = request.Currency,
                ValidUntil = DateTimeOffset.UtcNow.AddHours(2),
                ComputedAt = DateTimeOffset.UtcNow
            });
        })
        .WithName("ActuarialPricing")
        .WithSummary("Flakey upstream actuarial pricing endpoint (simulation only)");
    }
}

public record PricingRequest(
    string ProductCode,
    string CountryCode,
    decimal SumInsured,
    string Currency,
    Dictionary<string, string> RiskFactors);

public record PricingResponse(
    string QuoteId,
    decimal AnnualPremium,
    string Currency,
    DateTimeOffset ValidUntil,
    DateTimeOffset ComputedAt);
