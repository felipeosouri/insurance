namespace InsuranceTech.Integration.Idempotency;

/// <summary>
/// Provides idempotent execution semantics for HTTP mutations (POST, PUT, PATCH).
///
/// On the first call with a given key: executes the operation and caches the result.
/// On subsequent calls with the same key: returns the cached result without re-executing.
///
/// This protects against:
/// - Client-side retries re-submitting the same request (e.g., network timeout on response).
/// - APIM retry policies re-sending the same operation.
/// - Double-submission from the browser/app.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Executes the operation if the key has not been seen before; otherwise returns
    /// the previously cached response.
    /// </summary>
    /// <param name="key">Unique idempotency key for this operation.</param>
    /// <param name="execute">The HTTP operation to execute on cache miss.</param>
    /// <param name="ttl">How long to retain the cached response.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response (either fresh or replayed from cache) and whether it was a duplicate.</returns>
    Task<IdempotencyResult> GetOrCreateAsync(
        string key,
        Func<CancellationToken, Task<HttpResponseMessage>> execute,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of an idempotent operation execution.
/// </summary>
public sealed class IdempotencyResult
{
    /// <summary>
    /// True if this was a duplicate request and the response was served from cache.
    /// False if the operation was executed fresh.
    /// </summary>
    public bool WasDuplicate { get; init; }

    /// <summary>The HTTP response (either fresh or replayed).</summary>
    public required HttpResponseMessage Response { get; init; }
}
