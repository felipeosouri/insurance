# Prompt 04 — Resilience Pipeline Order

**Used for:** SPEC-002 — Section 2 (Pipeline Architecture)  
**Output:** `src/InsuranceTech.Integration/Resilience/ResiliencePipelineFactory.cs`

---

## Prompt

```
I need to design the Polly v8 resilience pipeline for outbound HTTP calls 
in an InsuranceTech platform. The pipeline must include:
- Bulkhead (concurrency limiter)
- Circuit Breaker
- Timeout
- Retry with exponential backoff + jitter

Before writing any code, answer:

1. What is the correct order of these strategies in the pipeline and WHY?
   Specifically: should timeout be inside or outside the retry loop?
   
2. If timeout is OUTSIDE retry (outermost), what failure scenario occurs?

3. If timeout is INSIDE retry (innermost), what guarantee does that give?

4. Why must Bulkhead be the OUTERMOST strategy?

5. Why must Circuit Breaker be OUTSIDE the retry but INSIDE the bulkhead?
   What would happen if circuit breaker were inside the retry?

6. Which HTTP status codes should trigger retry? Which should NOT?
   Specifically: should 429 (Too Many Requests) trigger retry? Why or why not?

7. What is the formula for exponential backoff with jitter?
   Why is jitter necessary in a multi-instance deployment?

8. In Polly v8 (ResiliencePipelineBuilder), strategies are added in 
   "outer to inner" order. Write the AddXxx calls in the correct sequence.

Constraint: This runs in .NET 8 using Polly.Core 8.x 
(not Polly v7 — the API is different).
```

---

## Key Insights Produced

**Correct order: Bulkhead → CircuitBreaker → Timeout → Retry**

The mental model is "onion layers" — outermost executes first on the way in, last on the way out:

```
Request → [Bulkhead] → [CircuitBreaker] → [Timeout] → [Retry] → HTTP call
```

**Why Timeout INSIDE Retry:**
- Outside (outermost): A 5s timeout would be consumed by the FIRST slow attempt. No retries would ever execute because the total budget is already exhausted.
- Inside (inside retry): Each attempt gets a FRESH 5s budget. With 3 retries, worst case = 3 × 5s = 15s total, which is knowable and bounded.

**Why CircuitBreaker OUTSIDE Retry:**
- If CB were inside retry, a broken circuit would fail each attempt, incrementing the retry counter, but the circuit would never see the full failure rate because retries mask the errors.
- Outside retry: When CB opens, it short-circuits BEFORE the retry strategy, failing fast immediately. The retry never fires — which is correct, because retrying against an open circuit wastes time.

**Why 429 should NOT retry immediately:**
- 429 means the server is telling you to back off. Retrying it (even with backoff) adds load to an already-overloaded system.
- Correct approach: respect the `Retry-After` header if present, or treat 429 as non-retryable and let it propagate.

**Jitter formula:**
```
delay = baseDelay * 2^(attempt-1) + Random(0, baseDelay * 0.5)
```
Without jitter, all service instances retry at the same intervals → synchronized thundering herd → cascading failure.

**Polly v8 builder order (outer → inner):**
```csharp
builder
  .AddConcurrencyLimiter(...)   // Bulkhead (outermost)
  .AddCircuitBreaker(...)       // CircuitBreaker
  .AddTimeout(...)              // Timeout (per attempt)
  .AddRetry(...);               // Retry (innermost)
```
