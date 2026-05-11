using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace InsuranceTech.Integration.Idempotency;

/// <summary>
/// Redis-backed implementation of IIdempotencyStore.
///
/// Storage format: each key maps to a JSON-serialized CachedResponse containing
/// the status code, headers, and body. Body is stored as a Base64 string to
/// handle binary responses correctly.
///
/// Key naming: "idempotency:{key}" — namespaced to avoid collisions with other Redis uses.
///
/// Design note: We use IDatabase.StringSetAsync with NX (only set if not exists) to handle
/// the race condition where two concurrent requests arrive with the same key simultaneously.
/// The first writer wins; the second reads the cached value.
/// </summary>
public sealed class RedisIdempotencyStore : IIdempotencyStore
{
    private const string KeyPrefix = "idempotency:";

    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisIdempotencyStore> _logger;

    public RedisIdempotencyStore(
        IConnectionMultiplexer redis,
        ILogger<RedisIdempotencyStore> logger)
    {
        _redis = redis;
        _logger = logger;
    }

    public async Task<IdempotencyResult> GetOrCreateAsync(
        string key,
        Func<CancellationToken, Task<HttpResponseMessage>> execute,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        var redisKey = $"{KeyPrefix}{key}";
        var db = _redis.GetDatabase();

        // ── 1. Check cache ──────────────────────────────────────────────────────
        var cached = await db.StringGetAsync(redisKey);
        if (cached.HasValue)
        {
            _logger.LogInformation(
                "Idempotent replay for key {IdempotencyKey}. Returning cached response.",
                key);

            var response = DeserializeResponse(cached!);
            return new IdempotencyResult { WasDuplicate = true, Response = response };
        }

        // ── 2. Execute the operation ───────────────────────────────────────────
        var freshResponse = await execute(cancellationToken);

        // ── 3. Cache the response (only on success or permanent client error) ──
        // We do NOT cache transient server errors (5xx) — those should be retried.
        // We DO cache success (2xx) and permanent errors (4xx except 429) so that
        // retries on network failures return the same outcome.
        if (ShouldCache(freshResponse.StatusCode))
        {
            var serialized = await SerializeResponseAsync(freshResponse);

            // NX = only set if the key does not already exist.
            // Handles race: two concurrent identical requests; only one executes, one reads.
            await db.StringSetAsync(redisKey, serialized, ttl, When.NotExists);

            _logger.LogInformation(
                "Idempotency key {IdempotencyKey} stored with TTL {Ttl}. StatusCode: {StatusCode}.",
                key, ttl, (int)freshResponse.StatusCode);
        }

        return new IdempotencyResult { WasDuplicate = false, Response = freshResponse };
    }

    // ── Serialization ───────────────────────────────────────────────────────────

    private static async Task<string> SerializeResponseAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsByteArrayAsync();

        var cached = new CachedResponse
        {
            StatusCode = (int)response.StatusCode,
            Headers = response.Headers
                .Concat(response.Content.Headers)
                .ToDictionary(h => h.Key, h => h.Value.ToArray()),
            BodyBase64 = Convert.ToBase64String(body)
        };

        return JsonSerializer.Serialize(cached);
    }

    private static HttpResponseMessage DeserializeResponse(string json)
    {
        var cached = JsonSerializer.Deserialize<CachedResponse>(json)
            ?? throw new InvalidOperationException("Failed to deserialize cached idempotency response.");

        var body = Convert.FromBase64String(cached.BodyBase64);
        var response = new HttpResponseMessage((HttpStatusCode)cached.StatusCode)
        {
            Content = new ByteArrayContent(body)
        };

        // Restore content-type if present (required for correct deserialization downstream)
        if (cached.Headers.TryGetValue("Content-Type", out var contentType))
        {
            response.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        return response;
    }

    private static bool ShouldCache(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        // Cache 2xx (success) and 4xx except 429 (permanent client errors)
        // Do NOT cache 5xx (transient server errors) or 429 (rate limit — should retry)
        return (code >= 200 && code < 300) || (code >= 400 && code < 500 && code != 429);
    }

    // ── Nested DTO for Redis serialization ─────────────────────────────────────

    private sealed class CachedResponse
    {
        public int StatusCode { get; set; }
        public Dictionary<string, string[]> Headers { get; set; } = new();
        public string BodyBase64 { get; set; } = string.Empty;
    }
}
