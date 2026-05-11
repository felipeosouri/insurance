# Prompt 03 — Integration Framework Design

**Used for:** SPEC-002 — Integration Framework Spec  
**Output:** `specs/SPEC-002-integration-framework.md`, `src/InsuranceTech.Integration/`

---

## Prompt (Spec Phase — before any code)

```
Design the contract and behavior of a reusable C# integration framework 
(InsuranceTech.Integration NuGet package) before writing any implementation code.

The framework must provide:
- Timeouts (per attempt, not per total retry sequence)
- Retries with exponential backoff and jitter
- Circuit breaker per named external dependency
- Bulkhead isolation per dependency
- Idempotency key support (Redis-backed)
- OpenTelemetry distributed tracing (W3C TraceContext propagation)
- Centralized configuration via IOptions<T>
- Unified structured logging

Answer these questions BEFORE writing code:
1. What is the public interface? Define IResilientHttpClient and ResilientRequest.
2. What is the Polly pipeline order and WHY is each strategy at that position?
3. What errors should trigger retry vs not retry?
4. How does idempotency handle the race condition of two concurrent identical requests?
5. What telemetry does each call emit? Define the Activity tags and Metric names.
6. What does the appsettings.json configuration look like for a payment gateway vs an actuarial API?
7. What are the acceptance criteria (Definition of Done)?

Format this as SPEC-002. The spec must be complete enough that a developer 
could implement it correctly without asking clarifying questions.
```

---

## Prompt (Implementation Phase — after spec approved)

```
Implement SPEC-002 in C# / .NET 8 using:
- Polly v8 (ResiliencePipelineBuilder<HttpResponseMessage>)
- OpenTelemetry .NET SDK
- StackExchange.Redis for idempotency
- Microsoft.Extensions.Options for configuration
- IHttpClientFactory for HttpClient lifecycle management

Critical implementation details:
1. The Polly pipeline order must be: Bulkhead → CircuitBreaker → Timeout → Retry
   (timeout is PER ATTEMPT, inside the retry loop)
2. HttpRequestMessage must be cloned on each retry attempt (it's single-use after Send)
3. The Redis idempotency store must use StringSetAsync with When.NotExists (NX flag)
   to handle concurrent duplicate requests atomically
4. Only cache 2xx and 4xx (not 5xx or 429) in the idempotency store
5. Circuit breaker state changes (Open/HalfOpen/Closed) must emit OTel metrics
   AND log at ERROR/INFO level respectively
6. Registration must be a single extension method: services.AddIntegrationFramework(config)

Produce production-quality code with XML documentation comments.
Each design decision in the code must reference the spec section it implements.
```

---

## Key Insights

**Why timeout inside retry?** If timeout were outside (outermost), one slow attempt would exhaust the entire time budget before retries could execute. With timeout inside retry, each attempt gets a fresh 5-second budget.

**Why NX on Redis?** Without `When.NotExists`, two concurrent requests with the same key could both miss the cache, both execute, and both try to store — defeating idempotency. NX makes the first writer win atomically.

**Why clone HttpRequestMessage?** `HttpClient.SendAsync()` reads the Content stream once. After a request is sent, the Content stream is exhausted and the message cannot be resent. Cloning creates a fresh message with a fresh stream for each attempt.
