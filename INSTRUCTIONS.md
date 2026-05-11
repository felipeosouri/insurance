# INSTRUCTIONS — Setup, Run & Test Guide

**InsuranceTech Multi-Country Digital Direct Channel**  
**Assessment: Section C — Demo Service & Reliability Test**

---

## Prerequisites

| Tool | Version | Install |
|---|---|---|
| .NET SDK | 8.0+ | https://dotnet.microsoft.com/download/dotnet/8 |
| Docker Desktop | Latest | https://www.docker.com/products/docker-desktop/ |
| Git | Any | https://git-scm.com/ |

---

## Option A — One Command (Docker Compose)

```bash
# From repository root
docker-compose up
```

This starts:
- **Redis 7** on `localhost:6379` (idempotency store + quote cache)
- **Demo Service** on `localhost:5000`

Access Swagger UI: **http://localhost:5000/swagger**

To change failure mode without rebuild:
```bash
# Set environment variable (overrides appsettings.json)
DemoService__FailureMode=Degraded docker-compose up
```

---

## Option B — Local Development (.NET CLI)

### Step 1 — Start Redis
```bash
docker run -d --name insurancetech-redis -p 6379:6379 redis:7-alpine
```

### Step 2 — Build the solution
```bash
cd src
dotnet build InsuranceTech.sln
```

### Step 3 — Run the Demo Service
```bash
cd InsuranceTech.DemoService
dotnet run
```

Output:
```
info: Microsoft.Hosting.Lifetime[14]
      Now listening on: http://localhost:5000
info: Microsoft.Hosting.Lifetime[0]
      Application started. Press Ctrl+C to shut down.
```

---

## Testing Each Resilience Scenario

### Scenario 1 — Happy Path (Healthy mode)
```bash
# appsettings.json: "FailureMode": "Healthy"
curl -X POST http://localhost:5000/quotes \
  -H "Content-Type: application/json" \
  -d '{"productCode":"AUTO-MX-001","countryCode":"MX","sumInsured":500000,"currency":"MXN","riskFactors":{}}'

# Expected: HTTP 200 with quote in ~100-200ms
# { "quoteId": "Q-...", "annualPremium": 7500.00, "idempotentReplay": false }
```

### Scenario 2 — Retry (RandomFailure mode)
```bash
# appsettings.json: "FailureMode": "RandomFailure"
curl -X POST http://localhost:5000/quotes \
  -H "Content-Type: application/json" \
  -d '{"productCode":"AUTO-MX-001","countryCode":"MX","sumInsured":500000,"currency":"MXN"}'

# Expected: HTTP 200 after 1-3 retries (1-5 seconds total)
# Logs show: WARN | dependency=ActuarialApi attempt=1/3 statusCode=500 delayMs=...
# On exhaustion: HTTP 502
```

### Scenario 3 — Timeout (LatencySpike mode)
```bash
# appsettings.json: "FailureMode": "LatencySpike"
curl -X POST http://localhost:5000/quotes \
  -H "Content-Type: application/json" \
  -d '{"productCode":"AUTO-MX-001","countryCode":"MX","sumInsured":500000,"currency":"MXN"}'

# Expected: HTTP 503 after ~15s (3 attempts × 5s timeout + backoff)
# { "title": "Pricing service timeout", ... }
# Logs show: WARN | Timeout after 5000ms
```

### Scenario 4 — Circuit Breaker (Degraded mode)
```bash
# appsettings.json: "FailureMode": "Degraded"

# Send 6+ requests quickly to trip the circuit:
for i in {1..8}; do
  curl -s -o /dev/null -w "%{http_code}\n" -X POST http://localhost:5000/quotes \
    -H "Content-Type: application/json" \
    -d '{"productCode":"AUTO-MX-001","countryCode":"MX","sumInsured":500000,"currency":"MXN"}'
done

# Expected output: mix of 200/502 initially, then fast 503s once CB opens
# Logs: ERROR | Circuit OPENED for dependency ActuarialApi. BreakDuration=30s
# After 30s: INFO | Circuit HALF-OPEN ... Circuit CLOSED
```

### Scenario 5 — Idempotency
```bash
# Send the same request twice with the same Idempotency-Key

# First call (executes and caches):
curl -X POST http://localhost:5000/quotes \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: demo-idem-001" \
  -d '{"productCode":"AUTO-MX-001","countryCode":"MX","sumInsured":500000,"currency":"MXN"}'
# { "quoteId": "Q-ABC123", "annualPremium": 7500.00, "idempotentReplay": false }

# Second call (returns cached, no upstream call):
curl -X POST http://localhost:5000/quotes \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: demo-idem-001" \
  -d '{"productCode":"AUTO-MX-001","countryCode":"MX","sumInsured":500000,"currency":"MXN"}'
# { "quoteId": "Q-ABC123", "annualPremium": 7500.00, "idempotentReplay": true }
# Logs: INFO | Idempotent replay for key demo-idem-001. Returning cached response.
```

---

## Configuration Reference

`src/InsuranceTech.DemoService/appsettings.json`:

```json
{
  "ConnectionStrings": {
    "Redis": "localhost:6379"
  },
  "DemoService": {
    "FailureMode": "RandomFailure"  // Healthy | RandomFailure | LatencySpike | Degraded
  },
  "Integration": {
    "Dependencies": {
      "ActuarialApi": {
        "BaseUrl": "http://localhost:5000",
        "Timeout": "00:00:05",          // 5 seconds per attempt
        "Retry": {
          "MaxAttempts": 3,
          "BaseDelay": "00:00:01",      // 1s base → 2s → 4s
          "UseJitter": true
        },
        "CircuitBreaker": {
          "FailureRatio": 0.5,          // Opens at 50% failure rate
          "MinimumThroughput": 5,       // Min 5 requests before tripping
          "SamplingDuration": "00:00:20",
          "BreakDuration": "00:00:30"   // Stays open 30 seconds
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

## Viewing Traces (Optional)

To see OpenTelemetry traces locally, start a Jaeger instance:

```bash
docker run -d --name jaeger \
  -p 16686:16686 \
  -p 4317:4317 \
  jaegertracing/all-in-one:latest

# Jaeger UI: http://localhost:16686
```

The demo service exports traces to `localhost:4317` (OTLP) by default.  
In production, this points to the Azure Application Insights OTLP endpoint.

---

## Stopping the Demo

```bash
# Docker Compose
docker-compose down

# Local Redis
docker stop insurancetech-redis && docker rm insurancetech-redis
```
