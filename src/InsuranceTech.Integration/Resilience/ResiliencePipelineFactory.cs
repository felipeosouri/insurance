using System.Net;
using InsuranceTech.Integration.Configuration;
using InsuranceTech.Integration.Telemetry;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace InsuranceTech.Integration.Resilience;

/// <summary>
/// Builds Polly ResiliencePipeline instances from DependencyOptions configuration.
///
/// Pipeline order (outermost → innermost, per SPEC-002 §6):
///   [1] Bulkhead (ConcurrencyLimiter)
///   [2] Circuit Breaker
///   [3] Timeout (per attempt)
///   [4] Retry
///   [5] HTTP call
///
/// Each named dependency gets its own pipeline instance — this is the bulkhead isolation:
/// a saturated payment gateway cannot exhaust concurrency slots for actuarial calls.
/// </summary>
public sealed class ResiliencePipelineFactory
{
    private readonly ILoggerFactory _loggerFactory;

    public ResiliencePipelineFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    public ResiliencePipeline<HttpResponseMessage> Create(
        string dependencyName,
        DependencyOptions options)
    {
        var logger = _loggerFactory.CreateLogger($"InsuranceTech.Integration.Resilience.{dependencyName}");

        return new ResiliencePipelineBuilder<HttpResponseMessage>()
            // [1] Bulkhead — outermost, rejects immediately when concurrency exceeded
            .AddConcurrencyLimiter(new Polly.RateLimiting.ConcurrencyLimiterStrategyOptions
            {
                PermitLimit = options.Bulkhead.MaxConcurrency,
                QueueLimit = options.Bulkhead.QueueSize,
                OnQueueFull = args =>
                {
                    logger.LogWarning(
                        "Bulkhead limit reached for dependency {Dependency}. " +
                        "MaxConcurrency={MaxConcurrency}, QueueSize={QueueSize}. Request rejected.",
                        dependencyName,
                        options.Bulkhead.MaxConcurrency,
                        options.Bulkhead.QueueSize);
                    return ValueTask.CompletedTask;
                }
            })
            // [2] Circuit Breaker — fails fast if dependency is known-unhealthy
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<TimeoutRejectedException>()
                    .HandleResult(r => IsTransientFailure(r.StatusCode)),

                FailureRatio = options.CircuitBreaker.FailureRatio,
                MinimumThroughput = options.CircuitBreaker.MinimumThroughput,
                SamplingDuration = options.CircuitBreaker.SamplingDuration,
                BreakDuration = options.CircuitBreaker.BreakDuration,

                OnOpened = args =>
                {
                    logger.LogError(
                        "Circuit OPENED for dependency {Dependency}. " +
                        "BreakDuration={BreakDuration}s. Outcome: {Outcome}.",
                        dependencyName,
                        options.CircuitBreaker.BreakDuration.TotalSeconds,
                        args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());

                    IntegrationTelemetry.RecordCircuitBreakerStateChange(
                        dependencyName, "Open");

                    return ValueTask.CompletedTask;
                },
                OnClosed = args =>
                {
                    logger.LogInformation(
                        "Circuit CLOSED for dependency {Dependency}. Service recovered.",
                        dependencyName);

                    IntegrationTelemetry.RecordCircuitBreakerStateChange(
                        dependencyName, "Closed");

                    return ValueTask.CompletedTask;
                },
                OnHalfOpened = args =>
                {
                    logger.LogInformation(
                        "Circuit HALF-OPEN for dependency {Dependency}. Sending probe request.",
                        dependencyName);

                    IntegrationTelemetry.RecordCircuitBreakerStateChange(
                        dependencyName, "HalfOpen");

                    return ValueTask.CompletedTask;
                }
            })
            // [3] Timeout — per attempt (each retry attempt has its own timeout)
            .AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = options.Timeout,
                OnTimeout = args =>
                {
                    logger.LogWarning(
                        "Timeout after {Timeout}ms for dependency {Dependency}.",
                        options.Timeout.TotalMilliseconds,
                        dependencyName);
                    return ValueTask.CompletedTask;
                }
            })
            // [4] Retry — innermost resilience layer
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<TimeoutRejectedException>()
                    .HandleResult(r => IsTransientFailure(r.StatusCode)),

                MaxRetryAttempts = options.Retry.MaxAttempts,
                BackoffType = DelayBackoffType.Exponential,
                Delay = options.Retry.BaseDelay,
                MaxDelay = options.Retry.MaxDelay,
                UseJitter = options.Retry.UseJitter,

                OnRetry = args =>
                {
                    var reason = args.Outcome.Exception?.GetType().Name
                        ?? args.Outcome.Result?.StatusCode.ToString()
                        ?? "Unknown";

                    logger.LogWarning(
                        "Retry attempt {Attempt}/{MaxAttempts} for dependency {Dependency}. " +
                        "Reason: {Reason}. Delay: {DelayMs}ms.",
                        args.AttemptNumber + 1,
                        options.Retry.MaxAttempts,
                        dependencyName,
                        reason,
                        args.RetryDelay.TotalMilliseconds);

                    IntegrationTelemetry.RecordRetryAttempt(
                        dependencyName,
                        args.AttemptNumber + 1,
                        reason);

                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    /// <summary>
    /// Determines whether an HTTP status code represents a transient failure
    /// that should be retried.
    ///
    /// Transient (retry): 500, 502, 503, 504, 429 (rate limited)
    /// Permanent (do not retry): 400, 401, 403, 404, 409, 422
    /// </summary>
    private static bool IsTransientFailure(HttpStatusCode statusCode)
    {
        return statusCode switch
        {
            HttpStatusCode.InternalServerError => true,   // 500
            HttpStatusCode.BadGateway => true,             // 502
            HttpStatusCode.ServiceUnavailable => true,     // 503
            HttpStatusCode.GatewayTimeout => true,         // 504
            HttpStatusCode.TooManyRequests => true,        // 429
            _ => false
        };
    }
}
