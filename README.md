# InsuranceTech — Multi-Country Digital Direct Channel

**Technical Lead Practical Assessment | Azure · C# / .NET 8 | Spec-Driven Approach**

---

## Overview

This repository contains the complete Technical Lead assessment submission for an InsuranceTech Multi-Country Digital Direct Channel platform. The solution is built on Azure, implemented in C# / .NET 8, and follows a **spec-driven development approach**: every architectural decision was preceded by a written specification.

The platform enables customers and brokers in multiple Latin American countries (🇲🇽 MX · 🇨🇴 CO · 🇨🇱 CL · 🇵🇪 PE · 🇦🇷 AR) to quote, purchase, manage, and claim insurance policies entirely online.

---

## Assessment Sections

| Section | Description | Deliverable |
|---|---|---|
| **A** | Architecture & 12-Week Roadmap | `specs/SPEC-001-architecture.md` + Word doc + Diagrams |
| **B** | Reusable Integration Framework | `src/InsuranceTech.Integration/` |
| **C** | Demo Service & Reliability Test | `src/InsuranceTech.DemoService/` |
| **D** | Technical Decision Record | `specs/TDR-001-integration-and-architecture-decisions.md` |

---

## Architecture at a Glance

```
Clients (Web · Mobile · Partner Portal)
         │
   Azure Front Door  (WAF · Geo-routing · CDN)
         │
   Azure APIM  (Auth · Idempotency Key · Per-country routing)
         │
   AKS Microservices  (namespace per country · HPA + KEDA)
   ├── Quote Service     — Cache-Aside (Redis) · Bulkhead
   ├── Policy Service    — Idempotency · Outbox Pattern
   ├── Payment Service   — Circuit Breaker · Retry
   ├── Claims Service    — Async (Service Bus) · Saga
   └── Notification Svc  — Async consumer
         │
   Integration Layer
   ├── InsuranceTech.Integration (NuGet)  — Polly · OTel · Redis
   ├── Azure Service Bus  (Topics + DLQ · Exactly-Once)
   ├── Azure Cache for Redis  (Idempotency + Quote cache)
   └── Azure Key Vault  (Managed Identity · per country)
         │
   External Partners  (CB per dependency)
   Payment GW · Actuarial APIs · Gov APIs · Reinsurance
         │
   Data Layer  (data residency per country)
   Cosmos DB · Azure SQL · Blob Storage · Event Hub
         │
   Observability
   App Insights · Azure Monitor · Log Analytics · OpenTelemetry
```

---

## Repository Structure

```
├── README.md                          # This file
├── INSTRUCTIONS.md                    # Setup and run guide
├── docker-compose.yml                 # One-command demo startup
│
├── specs/                             # Spec-driven artifacts
│   ├── SPEC-000-project-context.md    # Day-0: business context, NFRs, constraints
│   ├── ADR-001-messaging-platform.md  # Decision: Service Bus vs Event Grid
│   ├── SPEC-001-architecture.md       # Architecture + 12-week roadmap
│   ├── SPEC-002-integration-framework.md  # Framework contracts before code
│   ├── SPEC-003-demo-service.md       # Demo service failure scenarios
│   ├── TDR-001-integration-and-architecture-decisions.md  # Section D
│   └── COMPLIANCE-CHECKLIST.md       # Requirement vs deliverable mapping
│
├── src/
│   ├── InsuranceTech.sln              # Visual Studio solution
│   ├── InsuranceTech.Integration/     # Section B — Reusable framework
│   │   ├── Configuration/IntegrationOptions.cs
│   │   ├── Http/IResilientHttpClient.cs
│   │   ├── Http/ResilientHttpClient.cs
│   │   ├── Idempotency/IIdempotencyStore.cs
│   │   ├── Idempotency/RedisIdempotencyStore.cs
│   │   ├── Resilience/ResiliencePipelineFactory.cs
│   │   ├── Telemetry/IntegrationTelemetry.cs
│   │   └── Extensions/ServiceCollectionExtensions.cs
│   └── InsuranceTech.DemoService/     # Section C — Demo service
│       ├── Program.cs
│       ├── FlakeyActuarialService.cs
│       ├── appsettings.json
│       └── Dockerfile
│
├── prompts/                           # AI-assisted spec-driven prompts
│   └── ...
│
└── deliverables/                      # Final submission files
    ├── Technical_Lead_Assessment_FINAL.docx
    ├── diagram1_azure_architecture.svg
    ├── diagram2_integration_framework.svg
    └── diagram3_business_flows.svg
```

---

## Quick Start

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)

### Option A — Docker Compose (recommended)
```bash
docker-compose up
# Service: http://localhost:5000
# Swagger: http://localhost:5000/swagger
```

### Option B — Run locally
```bash
# 1. Start Redis
docker run -d -p 6379:6379 redis:7-alpine

# 2. Run the demo service
cd src/InsuranceTech.DemoService
dotnet run

# Service: http://localhost:5000
# Swagger: http://localhost:5000/swagger
```

---

## Demo Service — Failure Modes

Change `DemoService:FailureMode` in `appsettings.json` to switch scenarios:

| Mode | Behavior | Pattern Demonstrated |
|---|---|---|
| `Healthy` | All requests succeed (50–200ms) | Happy path |
| `RandomFailure` | 40% → HTTP 500 | Retry + Exponential Backoff + Jitter |
| `LatencySpike` | 30% → 12-second delay | Timeout (5s) + Retry |
| `Degraded` | 60% failure sustained | Circuit Breaker opens → fast-fail → recovery |

**Test idempotency:**
```bash
# Call twice with same key — second call returns cached response
curl -X POST http://localhost:5000/quotes \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: test-key-001" \
  -d '{"productCode":"AUTO-MX","countryCode":"MX","sumInsured":500000,"currency":"MXN"}'
```

---

## Integration Framework Usage

```csharp
// Register in Program.cs — one line
builder.Services.AddIntegrationFramework(builder.Configuration);

// Inject and use
public class QuoteService(IResilientHttpClient client)
{
    public async Task<Quote> GetQuoteAsync(QuoteRequest request)
    {
        var response = await client.SendAsync(new ResilientRequest
        {
            DependencyName = "ActuarialApi",     // maps to appsettings.json
            HttpRequest    = BuildRequest(request),
            IdempotencyKey = null                 // null = no dedup (safe for reads)
        });
        // Polly handles retry, CB, timeout, bulkhead automatically
        // OpenTelemetry span emitted automatically
    }
}
```

---

## Key Architectural Decisions

**Why Azure Service Bus over Event Grid?** DLQ per subscription, message deduplication, session ordering, pull model for backpressure. Critical in insurance where a lost payment event has financial and regulatory consequences. Full rationale: [ADR-001](specs/ADR-001-messaging-platform.md).

**Why Polly pipeline order Bulkhead → CB → Timeout → Retry?** Each layer has a specific responsibility and the order prevents wasted resources. Timeout is *per attempt* (inside retry) so each retry has its own time budget. Full rationale: [SPEC-002](specs/SPEC-002-integration-framework.md).

**Why Outbox Pattern on Policy and Payment?** Without it, a crash between the database commit and the Service Bus publish leaves a policy committed but no event published — the customer paid but nothing downstream knows. The Outbox guarantees eventual publication.

---

## Tech Stack

| Layer | Technology |
|---|---|
| Runtime | .NET 8 / C# |
| Resilience | Polly v8 (retry, circuit breaker, timeout, bulkhead) |
| Tracing | OpenTelemetry .NET (W3C TraceContext) |
| Idempotency Store | StackExchange.Redis |
| Configuration | Microsoft.Extensions.Options (IOptions) |
| API Framework | ASP.NET Core Minimal API |
| Cloud | Azure (Front Door, APIM, AKS, Service Bus, Redis, Cosmos DB, SQL, Key Vault, App Insights) |
| CI/CD | Azure DevOps Pipelines |

---

## Compliance

All 44 assessment requirements are met. See [COMPLIANCE-CHECKLIST.md](specs/COMPLIANCE-CHECKLIST.md) for the full traceability matrix.
