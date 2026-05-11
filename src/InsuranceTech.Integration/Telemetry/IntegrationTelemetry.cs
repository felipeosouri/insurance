using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace InsuranceTech.Integration.Telemetry;

/// <summary>
/// Centralized OpenTelemetry instrumentation for the Integration Framework.
///
/// Exposes:
/// - An ActivitySource for distributed tracing (spans).
/// - A Meter for metrics (retry counts, circuit breaker state changes, call durations).
///
/// Both are registered with the OpenTelemetry SDK via ServiceCollectionExtensions.
/// Consumers do not instantiate this class directly.
///
/// W3C TraceContext propagation is handled automatically by
/// OpenTelemetry.Instrumentation.Http when HttpClient is used through the
/// IHttpClientFactory. The traceparent and tracestate headers are injected
/// on every outbound request.
/// </summary>
public static class IntegrationTelemetry
{
    /// <summary>Source name used to identify spans from this framework in APM tools.</summary>
    public const string ActivitySourceName = "InsuranceTech.Integration";

    /// <summary>Meter name for custom metrics.</summary>
    public const string MeterName = "InsuranceTech.Integration";

    // ── ActivitySource (Tracing) ────────────────────────────────────────────────
    public static readonly ActivitySource ActivitySource =
        new(ActivitySourceName, version: "1.0.0");

    // ── Meter & Instruments (Metrics) ──────────────────────────────────────────
    private static readonly Meter Meter = new(MeterName, version: "1.0.0");

    private static readonly Counter<long> RetryCounter =
        Meter.CreateCounter<long>(
            name: "integration.retry.count",
            unit: "{retries}",
            description: "Number of retry attempts per dependency.");

    private static readonly Counter<long> CircuitBreakerStateCounter =
        Meter.CreateCounter<long>(
            name: "integration.circuit_breaker.state_changes",
            unit: "{changes}",
            description: "Circuit breaker state transitions per dependency.");

    private static readonly Counter<long> IdempotentReplayCounter =
        Meter.CreateCounter<long>(
            name: "integration.idempotency.replays",
            unit: "{replays}",
            description: "Number of idempotent replays (duplicate requests) per dependency.");

    private static readonly Histogram<double> CallDurationHistogram =
        Meter.CreateHistogram<double>(
            name: "integration.call.duration",
            unit: "ms",
            description: "Duration of outbound integration calls in milliseconds.");

    // ── Public recording methods ───────────────────────────────────────────────

    /// <summary>Starts an Activity (span) for an outbound integration call.</summary>
    public static Activity? StartCallActivity(string dependencyName, string httpMethod, string url)
    {
        var activity = ActivitySource.StartActivity(
            name: $"integration.{dependencyName}.{httpMethod.ToLowerInvariant()}",
            kind: ActivityKind.Client);

        activity?.SetTag("dependency.name", dependencyName);
        activity?.SetTag("http.method", httpMethod.ToUpperInvariant());
        activity?.SetTag("http.url", url);

        return activity;
    }

    /// <summary>Finalizes an Activity with the HTTP result.</summary>
    public static void CompleteCallActivity(
        Activity? activity,
        int statusCode,
        double durationMs,
        string dependencyName,
        bool idempotentReplay)
    {
        if (activity is null) return;

        activity.SetTag("http.status_code", statusCode);
        activity.SetTag("idempotency.duplicate", idempotentReplay);

        var success = statusCode is >= 200 and < 300;
        activity.SetStatus(success ? ActivityStatusCode.Ok : ActivityStatusCode.Error);

        CallDurationHistogram.Record(durationMs,
            new TagList
            {
                { "dependency.name", dependencyName },
                { "http.status_code", statusCode }
            });

        activity.Stop();
    }

    /// <summary>Records a retry attempt metric.</summary>
    public static void RecordRetryAttempt(string dependencyName, int attempt, string reason)
    {
        RetryCounter.Add(1,
            new TagList
            {
                { "dependency.name", dependencyName },
                { "attempt", attempt },
                { "reason", reason }
            });
    }

    /// <summary>Records a circuit breaker state change metric.</summary>
    public static void RecordCircuitBreakerStateChange(string dependencyName, string state)
    {
        CircuitBreakerStateCounter.Add(1,
            new TagList
            {
                { "dependency.name", dependencyName },
                { "state", state }
            });
    }

    /// <summary>Records an idempotent replay metric.</summary>
    public static void RecordIdempotentReplay(string dependencyName)
    {
        IdempotentReplayCounter.Add(1,
            new TagList { { "dependency.name", dependencyName } });
    }
}
