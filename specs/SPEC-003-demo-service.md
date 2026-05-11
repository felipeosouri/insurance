# SPEC-003 — Demo Service & Reliability Test

**Document ID:** SPEC-003  
**Status:** Approved  
**Author:** Technical Lead  
**Created:** 2026-05-11  
**Depends on:** SPEC-002  

---

## 1. Purpose

Specify and implement a minimal demo service that exercises the Integration Framework under simulated failure conditions. This is the Section C deliverable.

---

## 2. Scenario

The demo simulates the **Quote Service** calling an **Actuarial Pricing API** — a real pattern in InsuranceTech where premium computation depends on an external (often unreliable) pricing engine.

The FlakeyActuarialService simulates real-world failure modes:
- Random 500 errors (transient server failures).
- Induced latency spikes (timeout triggers).
- A "degraded mode" period (circuit breaker trigger).

---

## 3. Endpoints

| Endpoint | Description |
|---|---|
| `POST /quotes` | Calls FlakeyActuarialService through the Integration Framework. Returns quote or degraded response. |
| `GET /quotes/{id}` | Reads a cached quote (safe read, no idempotency check). |
| `GET /health` | Health check endpoint. |
| `GET /circuit-status` | Shows current circuit breaker state (for demo purposes). |

---

## 4. FlakeyActuarialService Behavior

Configurable failure modes via `appsettings.json`:

| Mode | Behavior | Resilience pattern triggered |
|---|---|---|
| `RandomFailure` | 40% of requests return HTTP 500 | Retry with backoff |
| `LatencySpike` | 30% of requests sleep for 12 seconds | Timeout + Retry |
| `Degraded` | 60% failure rate for 45 seconds | Circuit Breaker opens |
| `Healthy` | All requests succeed in < 200ms | Normal path |

---

## 5. Expected Behavior Under Failure

### 5.1 Retry Scenario
Request hits a 500 → framework retries up to 3 times with exponential backoff → succeeds on retry 2. Client receives 200. Logs show retry attempts.

### 5.2 Timeout Scenario
Request takes 12 seconds → timeout triggers at 5 seconds → retry with fresh attempt → if retries exhaust, `TimeoutRejectedException` propagates → service returns HTTP 503 with `Retry-After` header.

### 5.3 Circuit Breaker Scenario
After enough failures, circuit opens → subsequent requests fail fast (< 5ms, no call to upstream) → logs show "circuit OPEN" → after 30 seconds, circuit half-opens → probe request succeeds → circuit closes.

### 5.4 Idempotency Scenario
POST `/quotes` with `Idempotency-Key: demo-key-001` twice → first call executes and caches → second call returns same response from Redis with `X-Idempotent-Replay: true` header.

---

## 6. How to Run

```bash
# From the solution root
cd src/InsuranceTech.DemoService
dotnet run

# The service starts on http://localhost:5000
# Swagger UI available at http://localhost:5000/swagger
```

Prerequisites: Redis running locally (`docker run -p 6379:6379 redis:7`).

---

## 7. Document History

| Version | Date | Author | Notes |
|---|---|---|---|
| 1.0 | 2026-05-11 | Technical Lead | Initial spec |
