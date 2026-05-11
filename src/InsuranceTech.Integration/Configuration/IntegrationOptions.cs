namespace InsuranceTech.Integration.Configuration;

/// <summary>
/// Root configuration for the Integration Framework.
/// Bind to the "Integration" section in appsettings.json.
///
/// Each key in Dependencies maps to a named external dependency (e.g., "ActuarialApi", "PaymentGateway").
/// Services reference dependencies by name when calling IResilientHttpClient.
/// </summary>
public sealed class IntegrationOptions
{
    public const string SectionName = "Integration";

    /// <summary>
    /// Per-dependency resilience and connection options.
    /// Key = dependency name used in ResilientRequest.DependencyName.
    /// </summary>
    public Dictionary<string, DependencyOptions> Dependencies { get; set; } = new();
}

/// <summary>
/// Resilience and connection configuration for a single named external dependency.
/// </summary>
public sealed class DependencyOptions
{
    /// <summary>Base URL for the dependency. All requests are relative to this URL.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Per-attempt timeout. Each retry attempt enforces this independently.
    /// Default: 10 seconds.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    public RetryOptions Retry { get; set; } = new();
    public CircuitBreakerOptions CircuitBreaker { get; set; } = new();
    public BulkheadOptions Bulkhead { get; set; } = new();

    /// <summary>
    /// TTL for idempotency keys stored in Redis for this dependency.
    /// Default: 24 hours. Covers any realistic retry window.
    /// </summary>
    public TimeSpan IdempotencyTtl { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>
/// Retry configuration. Uses exponential backoff with optional jitter.
/// Formula: delay = min(BaseDelay * 2^attempt, MaxDelay) [+ jitter if UseJitter=true]
/// </summary>
public sealed class RetryOptions
{
    /// <summary>Maximum number of retry attempts (not counting the initial attempt). Default: 3.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Base delay for the first retry. Doubles each subsequent attempt. Default: 1 second.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum delay cap regardless of backoff calculation. Default: 30 seconds.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When true, adds random jitter to each delay.
    /// This is critical in distributed systems to prevent retry storms
    /// when many instances simultaneously hit a recovering service.
    /// Default: true.
    /// </summary>
    public bool UseJitter { get; set; } = true;
}

/// <summary>
/// Circuit breaker configuration.
/// The circuit opens when failure rate exceeds FailureRatio over SamplingDuration,
/// provided at least MinimumThroughput requests have been made.
/// </summary>
public sealed class CircuitBreakerOptions
{
    /// <summary>
    /// Failure ratio threshold that triggers the circuit to open (0.0 – 1.0).
    /// 0.5 = open when 50% of requests fail. Default: 0.5.
    /// </summary>
    public double FailureRatio { get; set; } = 0.5;

    /// <summary>
    /// Minimum number of requests in the sampling window before the circuit can trip.
    /// Prevents opening on small sample sizes. Default: 10.
    /// </summary>
    public int MinimumThroughput { get; set; } = 10;

    /// <summary>Sliding window duration for failure measurement. Default: 30 seconds.</summary>
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long the circuit stays open before transitioning to Half-Open.
    /// During this period, all requests fail fast without hitting the dependency.
    /// Default: 30 seconds.
    /// </summary>
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Bulkhead (concurrency limiter) configuration.
/// Limits concurrent calls to a dependency to prevent thread pool exhaustion.
/// When MaxConcurrency + QueueSize is reached, further requests are rejected immediately.
/// </summary>
public sealed class BulkheadOptions
{
    /// <summary>Maximum concurrent calls to this dependency. Default: 20.</summary>
    public int MaxConcurrency { get; set; } = 20;

    /// <summary>
    /// Number of requests allowed to queue while waiting for a slot.
    /// When the queue is full, requests are rejected with a BulkheadRejectedException.
    /// Default: 10.
    /// </summary>
    public int QueueSize { get; set; } = 10;
}
