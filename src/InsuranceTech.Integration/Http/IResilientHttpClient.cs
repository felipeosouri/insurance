namespace InsuranceTech.Integration.Http;

/// <summary>
/// Abstraction for resilient outbound HTTP calls.
/// Inject this interface in service classes instead of HttpClient directly.
///
/// All calls go through the full resilience pipeline (retry, circuit breaker,
/// timeout, bulkhead) and are instrumented with OpenTelemetry tracing.
/// </summary>
public interface IResilientHttpClient
{
    /// <summary>
    /// Sends an HTTP request through the resilience pipeline configured for
    /// the specified dependency.
    /// </summary>
    /// <param name="request">The request descriptor including dependency name and HTTP message.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The HTTP response from the dependency.</returns>
    /// <exception cref="Polly.CircuitBreaker.BrokenCircuitException">
    /// Thrown when the circuit breaker for the dependency is open.
    /// </exception>
    /// <exception cref="Polly.Timeout.TimeoutRejectedException">
    /// Thrown when all retry attempts exhaust their timeouts.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the dependency name is not found in configuration.
    /// </exception>
    Task<HttpResponseMessage> SendAsync(
        ResilientRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Descriptor for a resilient outbound HTTP request.
/// </summary>
public sealed class ResilientRequest
{
    /// <summary>
    /// The name of the external dependency (must match a key in Integration:Dependencies config).
    /// Example: "ActuarialApi", "PaymentGateway", "GovernmentIdApi"
    /// </summary>
    public required string DependencyName { get; init; }

    /// <summary>
    /// The HTTP request to send. The framework clones this on each retry attempt
    /// since HttpRequestMessage is single-use.
    /// </summary>
    public required HttpRequestMessage HttpRequest { get; init; }

    /// <summary>
    /// Optional idempotency key for mutating operations (POST, PUT, PATCH).
    ///
    /// When provided:
    /// - On first call: executes the request, caches the response in Redis.
    /// - On duplicate call (same key): returns cached response without re-executing.
    ///
    /// Set to null for read operations (GET, HEAD) — idempotency check is skipped.
    ///
    /// Recommended format: "{serviceId}:{entityType}:{entityId}:{operationId}"
    /// Example: "policy-svc:policy:POL-MX-001:issue:a3f9..."
    /// </summary>
    public string? IdempotencyKey { get; init; }
}
