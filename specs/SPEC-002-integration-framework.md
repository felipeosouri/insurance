# SPEC-002 — Reusable Integration Framework

**Document ID:** SPEC-002  
**Status:** Approved  
**Author:** Technical Lead  
**Created:** 2026-05-11  
**Depends on:** SPEC-000, SPEC-001, ADR-001  

---

## 1. Purpose

This document specifies the design and contracts of the reusable Integration Framework before any code is written. The framework is the single, standardized mechanism through which all InsuranceTech microservices communicate with external APIs and each other. It is delivered as an internal NuGet package: `InsuranceTech.Integration`.

---

## 2. Problem Statement

Without a centralized framework:
- Each service implements resilience patterns independently → inconsistent behavior, bugs per team.
- Tracing context is dropped at service boundaries → no end-to-end visibility.
- Idempotency is forgotten or implemented differently → risk of duplicate policies and charges.
- Configuration is scattered across services → operational overhead.

---

## 3. Responsibilities

The framework is responsible for:

| Concern | What the framework provides |
|---|---|
| **Timeouts** | Enforced per dependency via configuration; not left to the OS socket timeout |
| **Retries** | Exponential backoff with jitter; configurable attempts and delay range per dependency |
| **Circuit Breaker** | Polly circuit breaker per named dependency; isolates failures |
| **Bulkhead** | Concurrency limiter per dependency; prevents thread pool exhaustion |
| **Idempotency** | Checks and stores idempotency keys in Redis before executing mutations |
| **Tracing** | Creates OpenTelemetry `Activity` spans per outbound call; propagates W3C TraceContext |
| **Logging** | Structured logs with correlation ID, dependency name, attempt number, outcome |
| **Configuration** | All resilience parameters externalized to `appsettings.json` via `IOptions` |

---

## 4. What the Framework Does NOT Do

- Does not implement business logic.
- Does not own the `HttpClient` lifecycle (that is `IHttpClientFactory`'s responsibility).
- Does not replace APIM — it operates inside the service, not at the gateway.
- Does not handle Service Bus messaging (that is a separate concern per service).

---

## 5. Public API Contract

### 5.1 Primary Interface

```csharp
public interface IResilientHttpClient
{
    Task<HttpResponseMessage> SendAsync(
        ResilientRequest request,
        CancellationToken cancellationToken = default);
}
```

### 5.2 Request Model

```csharp
public sealed class ResilientRequest
{
    // The named dependency (maps to IntegrationOptions.Dependencies key)
    public required string DependencyName { get; init; }

    // The HttpRequestMessage to send
    public required HttpRequestMessage HttpRequest { get; init; }

    // Optional idempotency key. If set, framework checks Redis before executing.
    // If null, no idempotency check is performed (safe for GET requests).
    public string? IdempotencyKey { get; init; }
}
```

### 5.3 Configuration Model

```csharp
// Root options — one entry per external dependency
public class IntegrationOptions
{
    public const string SectionName = "Integration";
    public Dictionary<string, DependencyOptions> Dependencies { get; set; } = new();
}

public class DependencyOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public RetryOptions Retry { get; set; } = new();
    public CircuitBreakerOptions CircuitBreaker { get; set; } = new();
    public BulkheadOptions Bulkhead { get; set; } = new();
}

public class RetryOptions
{
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);
    public bool UseJitter { get; set; } = true;
}

public class CircuitBreakerOptions
{
    public double FailureRatio { get; set; } = 0.5;   // 50% failure rate
    public int MinimumThroughput { get; set; } = 10;   // min requests before tripping
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}

public class BulkheadOptions
{
    public int MaxConcurrency { get; set; } = 20;
    public int QueueSize { get; set; } = 10;
}
```

### 5.4 Idempotency Store Interface

```csharp
public interface IIdempotencyStore
{
    Task<IdempotencyResult> GetOrCreateAsync(
        string key,
        Func<Task<HttpResponseMessage>> execute,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);
}

public sealed class IdempotencyResult
{
    public bool WasDuplicate { get; init; }
    public HttpResponseMessage Response { get; init; } = null!;
}
```

---

## 6. Resilience Pipeline Order

Polly executes strategies from outermost to innermost. Order matters:

```
Request In
    │
    ▼
[1] Bulkhead (concurrency limiter) ── rejects if too many concurrent calls
    │
    ▼
[2] Circuit Breaker ── fails fast if dependency is known-unhealthy
    │
    ▼
[3] Timeout ── enforces max wait time per attempt
    │
    ▼
[4] Retry ── retries on transient failures (wraps timeout + CB check)
    │
    ▼
[5] HTTP Call (HttpClient)
```

**Rationale for this order:**
- Bulkhead is outermost: rejects immediately if concurrency exceeded, no resources wasted.
- Circuit Breaker is before timeout: if circuit is open, fail fast without waiting.
- Timeout is per-attempt (inside retry): each attempt has its own timeout.
- Retry is innermost resilience layer: only retries transient errors, not CB-open or bulkhead-rejected.

---

## 7. Retry Conditions

The framework retries on:
- `HttpRequestException` (network failure, DNS failure).
- HTTP 500, 502, 503, 504 (server errors).
- HTTP 429 (rate limited — respects `Retry-After` header if present).

The framework does NOT retry on:
- HTTP 400, 401, 403, 404, 422 (client errors — retrying would not help).
- `BrokenCircuitException` (circuit is open — no point retrying).
- `TaskCanceledException` from timeout — the timeout strategy handles this.

---

## 8. Idempotency Flow

```
POST /policies/issue  [Idempotency-Key: abc-123]
        │
        ▼
ResilientHttpClient.SendAsync(request, idempotencyKey: "abc-123")
        │
        ▼
IIdempotencyStore.GetOrCreateAsync("abc-123", execute, ttl: 24h)
        │
        ├─ Key EXISTS in Redis ──► Return cached HttpResponseMessage (WasDuplicate: true)
        │                          Log: "Idempotent replay for key abc-123"
        │
        └─ Key NOT in Redis ──────► Execute HTTP call through resilience pipeline
                                    Store serialized response in Redis with TTL
                                    Return response (WasDuplicate: false)
```

---

## 9. Telemetry Contract

Every call through the framework emits:

**OpenTelemetry Activity (Span):**
- Name: `integration.{dependencyName}.{httpMethod}`
- Tags: `dependency.name`, `http.method`, `http.url`, `http.status_code`, `retry.attempt`, `idempotency.duplicate`
- Status: `Ok` on success, `Error` on final failure

**Structured Log entries:**
- On attempt start: `INFO | dependency={name} method={method} url={url} attempt={n}`
- On retry: `WARN | dependency={name} attempt={n} statusCode={code} delayMs={ms} reason={reason}`
- On circuit open: `ERROR | dependency={name} circuit=open breakDuration={seconds}s`
- On final failure: `ERROR | dependency={name} attempt={maxAttempts} outcome=failed`
- On idempotent replay: `INFO | dependency={name} idempotencyKey={key} duplicate=true`

All log entries include `TraceId` and `SpanId` automatically via OpenTelemetry integration with `ILogger`.

---

## 10. appsettings.json Configuration Example

```json
{
  "Integration": {
    "Dependencies": {
      "ActuarialApi": {
        "BaseUrl": "https://actuarial.internal.insureco.com",
        "Timeout": "00:00:05",
        "Retry": {
          "MaxAttempts": 3,
          "BaseDelay": "00:00:01",
          "MaxDelay": "00:00:30",
          "UseJitter": true
        },
        "CircuitBreaker": {
          "FailureRatio": 0.5,
          "MinimumThroughput": 10,
          "SamplingDuration": "00:00:30",
          "BreakDuration": "00:00:30"
        },
        "Bulkhead": {
          "MaxConcurrency": 20,
          "QueueSize": 10
        }
      },
      "PaymentGateway": {
        "BaseUrl": "https://api.paymentgateway.mx",
        "Timeout": "00:00:08",
        "Retry": {
          "MaxAttempts": 2,
          "BaseDelay": "00:00:02",
          "MaxDelay": "00:00:20",
          "UseJitter": true
        },
        "CircuitBreaker": {
          "FailureRatio": 0.4,
          "MinimumThroughput": 5,
          "SamplingDuration": "00:01:00",
          "BreakDuration": "00:01:00"
        },
        "Bulkhead": {
          "MaxConcurrency": 10,
          "QueueSize": 5
        }
      }
    }
  }
}
```

---

## 11. NuGet Dependencies

| Package | Version | Purpose |
|---|---|---|
| `Polly.Core` | 8.x | Core resilience abstractions |
| `Microsoft.Extensions.Http.Resilience` | 8.x | HttpClient + Polly integration |
| `OpenTelemetry` | 1.x | Distributed tracing |
| `OpenTelemetry.Extensions.Hosting` | 1.x | OTel DI integration |
| `OpenTelemetry.Instrumentation.Http` | 1.x | Auto-instrument HttpClient |
| `StackExchange.Redis` | 2.x | Redis idempotency store |
| `Microsoft.Extensions.Options` | 8.x | IOptions configuration |
| `Microsoft.Extensions.Logging` | 8.x | ILogger |

---

## 12. Acceptance Criteria (Definition of Done)

- [ ] `IResilientHttpClient.SendAsync` executes retries with exponential backoff and jitter on 5xx responses.
- [ ] Circuit breaker opens after configured failure threshold; subsequent calls fail fast without hitting the dependency.
- [ ] Circuit breaker half-opens and closes when dependency recovers.
- [ ] Timeout is enforced per attempt (not per total retry sequence).
- [ ] Bulkhead rejects calls when concurrency limit is exceeded.
- [ ] Idempotency key prevents duplicate execution; cached response returned on replay.
- [ ] Every call emits an OpenTelemetry span with correct tags.
- [ ] `traceparent` header is propagated on all outbound HTTP requests.
- [ ] All log entries include `TraceId` for correlation.
- [ ] Configuration drives all resilience parameters; no hardcoded values.
- [ ] Framework registers via `services.AddIntegrationFramework(configuration)` single call.

---

## 13. Document History

| Version | Date | Author | Notes |
|---|---|---|---|
| 1.0 | 2026-05-11 | Technical Lead | Initial spec — pre-implementation |
