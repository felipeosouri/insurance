# Prompt 06 — Demo Service Failure Scenarios

**Used for:** SPEC-003 — Demo Service Specification  
**Output:** `src/InsuranceTech.DemoService/`

---

## Prompt (Spec Phase)

```
Design a demo service that proves the integration framework works under failure conditions.

Context: The demo service simulates an insurance quoting flow where a Quote API 
calls an external ActuarialApi to get pricing. The ActuarialApi is notoriously 
unreliable in insurance tech (it's a third-party actuarial engine).

Before writing code, specify:

1. What failure scenarios must be demonstrable without code changes?
   Define each failure mode as a named mode (e.g., "Healthy", "Degraded").
   
2. For each failure mode, specify:
   - What the simulated behavior is (probability, delay, error type)
   - What the expected observable outcome is (HTTP status, log entries, timing)
   - How an interviewer/evaluator would verify it worked

3. How should failure mode be configured? 
   Options: environment variable, appsettings.json, HTTP endpoint at runtime?
   What are the trade-offs?

4. What API endpoint should the demo expose?
   Define the request/response contract for a quote request.

5. What should the idempotency demo show?
   How would you prove to an evaluator that a cached response was returned
   (not a second upstream call)?

6. How does the circuit breaker demo work end-to-end?
   What sequence of requests trips the circuit?
   How do you observe it opened?

Constraint: Must run with `docker-compose up` with zero configuration.
```

---

## Prompt (Implementation Phase)

```
Implement SPEC-003 in C# / .NET 8 Minimal API:

1. POST /quotes — accepts QuoteRequest, calls ActuarialApi via IResilientHttpClient
   - On BrokenCircuitException → HTTP 503 with problem details
   - On TimeoutRejectedException → HTTP 503 with "Pricing service timeout"  
   - On success → HTTP 200 with QuoteResponse (include idempotentReplay flag)

2. GET /health — simple health check returning 200

3. GET /failure-mode/{mode} — runtime failure mode change (no restart needed)
   - Valid modes: Healthy, RandomFailure, LatencySpike, Degraded

4. FlakeyActuarialService — simulates POST /actuarial/pricing:
   - Healthy: 50-200ms random delay, always 200
   - RandomFailure: 40% chance → HTTP 500, 60% → HTTP 200
   - LatencySpike: 30% chance → Task.Delay(12000ms) then 200, else normal
   - Degraded: 60% chance → HTTP 500, 40% → HTTP 200

5. The service must self-call: POST /quotes calls POST /actuarial/pricing 
   on the same host (localhost:5000) via the resilient client.
   This means both the caller and the flakey service run in the same process.

Produce structured logs with: dependency name, attempt number, status code, delay.
All exceptions must be caught and mapped to RFC 7807 Problem Details responses.
```

---

## Key Insights Produced

**Why self-calling (same process)?**
Simplifies the demo to a single container. In production, ActuarialApi would be an external service. For the demo, we route through the resilient client to localhost — this exercises the full pipeline (idempotency, retry, CB, timeout) with no second container needed.

**Why appsettings.json for failure mode + runtime endpoint?**
- `appsettings.json` allows demo without a running service (just change JSON, restart)
- `GET /failure-mode/{mode}` allows live switching during a demo presentation without restart
- Environment variable override (`DemoService__FailureMode=Degraded`) works with Docker Compose

**Circuit Breaker demo sequence:**
```
Requests 1-4:  Mix of 200/500 (below MinimumThroughput=5, CB stays closed)
Request 5+:    With 60% failure rate in Degraded mode, failure ratio > 0.5 threshold
After ~6-8 requests: CB opens → subsequent requests return 503 immediately (<5ms)
After 30s:     CB moves to Half-Open → one probe request sent
If probe succeeds: CB closes
```

**Idempotency proof:**
The `idempotentReplay: true` flag in the response is the proof. Additionally, logs show `"Idempotent replay for key {key}. Returning cached response."` — the second request produces no `attempt=` log lines because the upstream was never called.

**Timing as evidence:**
- Retry scenario: first successful response takes 2-6 seconds (retry delays visible)
- CB open scenario: subsequent requests return in <10ms (no network call)
- Timeout scenario: exactly 15s total (3 attempts × 5s timeout + ~2s backoff)
