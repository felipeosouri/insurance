using System.Diagnostics;
using InsuranceTech.Integration.Configuration;
using InsuranceTech.Integration.Idempotency;
using InsuranceTech.Integration.Resilience;
using InsuranceTech.Integration.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace InsuranceTech.Integration.Http;

/// <summary>
/// Primary entry point for all outbound HTTP calls in InsuranceTech services.
///
/// Combines:
/// - Resilience: retry, circuit breaker, timeout, bulkhead (via Polly pipeline per dependency).
/// - Idempotency: Redis-backed deduplication for mutating operations.
/// - Tracing: OpenTelemetry Activity spans with W3C TraceContext propagation.
/// - Logging: Structured logs for every call, retry, circuit state change, and replay.
///
/// Usage:
///   var response = await _resilientClient.SendAsync(new ResilientRequest
///   {
///       DependencyName = "ActuarialApi",
///       HttpRequest    = new HttpRequestMessage(HttpMethod.Post, "/pricing/compute"),
///       IdempotencyKey = null   // null = no idempotency check (safe for reads)
///   });
/// </summary>
public sealed class ResilientHttpClient : IResilientHttpClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IIdempotencyStore _idempotencyStore;
    private readonly IOptions<IntegrationOptions> _options;
    private readonly ResiliencePipelineFactory _pipelineFactory;
    private readonly ILogger<ResilientHttpClient> _logger;

    // Cache pipelines per dependency name — building a Polly pipeline is expensive.
    // Dictionary is populated lazily and never mutated after first access (thread-safe for reads).
    private readonly Dictionary<string, ResiliencePipeline<HttpResponseMessage>> _pipelines = new();
    private readonly object _pipelineLock = new();

    public ResilientHttpClient(
        IHttpClientFactory httpClientFactory,
        IIdempotencyStore idempotencyStore,
        IOptions<IntegrationOptions> options,
        ResiliencePipelineFactory pipelineFactory,
        ILogger<ResilientHttpClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _idempotencyStore = idempotencyStore;
        _options = options;
        _pipelineFactory = pipelineFactory;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<HttpResponseMessage> SendAsync(
        ResilientRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var dependencyOptions = GetDependencyOptions(request.DependencyName);
        var pipeline = GetOrBuildPipeline(request.DependencyName, dependencyOptions);
        var fullUrl = BuildUrl(dependencyOptions.BaseUrl, request.HttpRequest.RequestUri);

        _logger.LogInformation(
            "Integration call starting. Dependency={Dependency} Method={Method} Url={Url} IdempotencyKey={IdempotencyKey}",
            request.DependencyName,
            request.HttpRequest.Method,
            fullUrl,
            request.IdempotencyKey ?? "(none)");

        var stopwatch = Stopwatch.StartNew();
        using var activity = IntegrationTelemetry.StartCallActivity(
            request.DependencyName,
            request.HttpRequest.Method.Method,
            fullUrl);

        try
        {
            HttpResponseMessage response;
            bool idempotentReplay = false;

            if (request.IdempotencyKey is not null)
            {
                // ── Idempotent path ─────────────────────────────────────────────
                var result = await _idempotencyStore.GetOrCreateAsync(
                    key: request.IdempotencyKey,
                    execute: ct => ExecuteThroughPipelineAsync(pipeline, request, ct),
                    ttl: dependencyOptions.IdempotencyTtl,
                    cancellationToken: cancellationToken);

                response = result.Response;
                idempotentReplay = result.WasDuplicate;

                if (idempotentReplay)
                {
                    IntegrationTelemetry.RecordIdempotentReplay(request.DependencyName);
                }
            }
            else
            {
                // ── Non-idempotent path (reads, or mutations that don't require dedup) ──
                response = await ExecuteThroughPipelineAsync(pipeline, request, cancellationToken);
            }

            stopwatch.Stop();
            IntegrationTelemetry.CompleteCallActivity(
                activity,
                (int)response.StatusCode,
                stopwatch.ElapsedMilliseconds,
                request.DependencyName,
                idempotentReplay);

            _logger.LogInformation(
                "Integration call completed. Dependency={Dependency} StatusCode={StatusCode} DurationMs={DurationMs} IdempotentReplay={IdempotentReplay}",
                request.DependencyName,
                (int)response.StatusCode,
                stopwatch.ElapsedMilliseconds,
                idempotentReplay);

            return response;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            activity?.SetTag("exception.type", ex.GetType().Name);

            _logger.LogError(ex,
                "Integration call failed. Dependency={Dependency} DurationMs={DurationMs} Exception={ExceptionType}",
                request.DependencyName,
                stopwatch.ElapsedMilliseconds,
                ex.GetType().Name);

            throw;
        }
    }

    // ── Private helpers ─────────────────────────────────────────────────────────

    /// <summary>
    /// Executes the HTTP request through the Polly resilience pipeline.
    /// Each attempt creates a fresh clone of the HttpRequestMessage because
    /// HttpRequestMessage is not reusable after being sent once.
    /// </summary>
    private async Task<HttpResponseMessage> ExecuteThroughPipelineAsync(
        ResiliencePipeline<HttpResponseMessage> pipeline,
        ResilientRequest request,
        CancellationToken cancellationToken)
    {
        var httpClient = _httpClientFactory.CreateClient(request.DependencyName);

        return await pipeline.ExecuteAsync(async ct =>
        {
            // Clone the request for this attempt — HttpRequestMessage cannot be resent.
            var clonedRequest = await CloneRequestAsync(request.HttpRequest);
            return await httpClient.SendAsync(clonedRequest, ct);
        }, cancellationToken);
    }

    /// <summary>
    /// Clones an HttpRequestMessage so it can be resent on retry.
    /// HttpRequestMessage is single-use: once sent, its Content stream is consumed.
    /// </summary>
    private static async Task<HttpRequestMessage> CloneRequestAsync(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri);

        foreach (var header in original.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        if (original.Content is not null)
        {
            var body = await original.Content.ReadAsByteArrayAsync();
            clone.Content = new ByteArrayContent(body);

            foreach (var header in original.Content.Headers)
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return clone;
    }

    private DependencyOptions GetDependencyOptions(string dependencyName)
    {
        if (!_options.Value.Dependencies.TryGetValue(dependencyName, out var options))
        {
            throw new InvalidOperationException(
                $"No integration configuration found for dependency '{dependencyName}'. " +
                $"Add it to Integration:Dependencies in appsettings.json.");
        }
        return options;
    }

    private ResiliencePipeline<HttpResponseMessage> GetOrBuildPipeline(
        string dependencyName,
        DependencyOptions options)
    {
        if (_pipelines.TryGetValue(dependencyName, out var existing))
            return existing;

        lock (_pipelineLock)
        {
            if (_pipelines.TryGetValue(dependencyName, out existing))
                return existing;

            var pipeline = _pipelineFactory.Create(dependencyName, options);
            _pipelines[dependencyName] = pipeline;
            return pipeline;
        }
    }

    private static string BuildUrl(string baseUrl, Uri? requestUri)
    {
        if (requestUri is null) return baseUrl;
        return requestUri.IsAbsoluteUri
            ? requestUri.ToString()
            : $"{baseUrl.TrimEnd('/')}/{requestUri.ToString().TrimStart('/')}";
    }
}
