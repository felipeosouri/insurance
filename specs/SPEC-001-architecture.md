# SPEC-001 — End-to-End Target Architecture & 12-Week Roadmap

**Document ID:** SPEC-001  
**Status:** Approved  
**Author:** Technical Lead  
**Created:** 2026-05-11  
**Depends on:** SPEC-000, ADR-001  

---

## 1. Purpose

This document describes the end-to-end target architecture for the InsuranceTech Multi-Country Digital Direct Channel. It defines the Azure services selected, the integration patterns applied, and the rationale behind each decision. It also provides the 12-week technical roadmap organized by workstream.

This document is the Section A deliverable of the Technical Lead Assessment.

---

## 2. Architecture Overview

The platform is organized into eight logical layers. Each layer has a defined responsibility boundary and communicates with adjacent layers through explicit contracts.

```
┌─────────────────────────────────────────────────────────────┐
│  Client Channels (Web SPA, Mobile, Partner Portal)          │
├─────────────────────────────────────────────────────────────┤
│  Edge  ─  Azure Front Door (WAF, Geo-routing, CDN)          │
├─────────────────────────────────────────────────────────────┤
│  API Gateway  ─  Azure API Management (APIM)                │
├─────────────────────────────────────────────────────────────┤
│  Core Services  ─  Azure Kubernetes Service (AKS)           │
│  Quote · Policy · Payment · Claims · Notifications          │
├─────────────────────────────────────────────────────────────┤
│  Integration Layer                                          │
│  Integration Framework · Service Bus · Redis · Key Vault    │
├─────────────────────────────────────────────────────────────┤
│  External Partners                                          │
│  Payment Gateways · Actuarial APIs · Gov APIs · Reinsurance │
├─────────────────────────────────────────────────────────────┤
│  Data Layer                                                 │
│  Cosmos DB · Azure SQL · Blob Storage · Event Hub           │
├─────────────────────────────────────────────────────────────┤
│  Observability                                              │
│  App Insights · Azure Monitor · Log Analytics · OTel        │
└─────────────────────────────────────────────────────────────┘
```

---

## 3. Layer Definitions & Design Decisions

### 3.1 Client Channels

**What:** Web SPA (React or Angular), iOS/Android mobile apps, and a Partner Portal for brokers and agents.

**Design decision:** The web SPA and partner portal are statically hosted via Azure Static Web Apps (integrated with Front Door CDN). This eliminates server infrastructure for the front end and reduces attack surface.

**Multi-country handling:** Each country has its own subdomain (e.g., `mx.insureco.com`, `co.insureco.com`). The domain routes to the same SPA codebase, but a runtime configuration endpoint (served from APIM) returns the country-specific product catalog, field requirements, and payment options.

---

### 3.2 Edge Layer — Azure Front Door

**What:** Global entry point for all HTTPS traffic.

**Responsibilities:**
- **Geo-routing:** Routes each country's traffic to its closest Azure region (MX → East US / South Central US; CO/PE → East US 2; CL/AR → Brazil South).
- **WAF (Web Application Firewall):** Blocks OWASP top-10 threats, rate-limits scraping of the quote API (a real concern — competitors scrape pricing).
- **TLS termination:** TLS 1.2+ enforced; HTTP redirected to HTTPS at the edge.
- **CDN:** Static assets cached at edge nodes globally.
- **Health probes:** Routes around unhealthy origin endpoints automatically.

**High availability:** Front Door is a globally distributed service with Microsoft SLA of 99.99%. No additional redundancy configuration needed at this layer.

---

### 3.3 API Gateway — Azure API Management (APIM)

**What:** Centralized API gateway for all backend services.

**Responsibilities:**
- **Authentication & Authorization:** Validates JWT tokens issued by Azure AD B2C. No service handles auth independently.
- **Idempotency Key injection:** APIM policy generates and injects an `Idempotency-Key` header on POST requests to Policy and Payment services if the client does not provide one. This ensures idempotency even from clients that do not implement it.
- **Per-country routing policies:** APIM routes requests to the correct AKS namespace (country-specific) based on the `X-Country-Code` header or subdomain.
- **Rate limiting:** Per-client throttling prevents abuse of the quote API.
- **Versioning:** API versions are managed at the gateway, allowing backend services to evolve independently.
- **Request/response transformation:** Country-specific field mapping (RFC, RUT, RUC) applied at the gateway, not in service code.

**High availability:** APIM deployed in multi-region mode (primary + secondary region per zone). Failover managed by Front Door health probes.

---

### 3.4 Core Services — Azure Kubernetes Service (AKS)

**What:** Containerized microservices running on AKS.

**Services:**

| Service | Responsibility | Key Patterns |
|---|---|---|
| **Quote Service** | Computes premium estimates from risk data + actuarial APIs | Cache-Aside (Redis), Bulkhead, Retry |
| **Policy Service** | Issues, modifies, and cancels policies | Idempotency, Outbox Pattern, Circuit Breaker |
| **Payment Service** | Collects and refunds premiums via local gateways | Circuit Breaker, Retry + Backoff, Idempotency |
| **Claims Service** | Receives FNOL, initiates assessment workflow | Async (Service Bus), Saga Pattern |
| **Notification Service** | Sends email, SMS, push notifications | Async consumer, best-effort delivery |

**AKS configuration:**
- **Namespace per country:** Provides isolation of workloads; a resource exhaustion event in the MX namespace does not affect CO.
- **Horizontal Pod Autoscaler (HPA):** CPU/memory-based scaling for synchronous services (Quote, Policy).
- **KEDA:** Event-driven scaling for Service Bus consumers (Claims, Notification). Consumers scale with queue depth.
- **Pod Disruption Budgets:** Minimum 2 replicas always available per service to maintain availability during node upgrades.
- **Readiness/Liveness probes:** Services report health accurately; unhealthy pods removed from load balancer before causing errors.

---

### 3.5 Integration Layer

#### 3.5.1 Integration Framework (see SPEC-002 for full spec)

A reusable C# library (internal NuGet package) that all services use when calling external APIs or other services. It provides:
- Retry with exponential backoff and jitter (Polly).
- Circuit breaker (Polly).
- Timeout enforcement.
- Bulkhead isolation (separate Polly policies per external dependency).
- Idempotency key propagation.
- Distributed tracing via OpenTelemetry.
- Unified structured logging.

#### 3.5.2 Azure Service Bus

See ADR-001 for the full decision record. Topics and subscriptions are defined per business event. Each subscription has a Dead Letter Queue monitored by Azure Monitor alerts.

#### 3.5.3 Azure Cache for Redis

**Usage patterns:**
- **Cache-Aside for quotes:** Actuarial pricing results cached for 5 minutes per {product, risk profile, country}. Reduces actuarial API load by ~80% during campaigns.
- **Idempotency store:** Idempotency keys for payment and policy operations stored with a 24-hour TTL.
- **Session token cache:** Azure AD B2C token introspection results cached to reduce identity provider calls.

**Configuration:** Azure Cache for Redis Premium tier with geo-replication between primary and secondary regions per country.

#### 3.5.4 Azure Key Vault

One Key Vault per country (enforces data residency for secrets). All services retrieve credentials at startup via Managed Identity — no secrets in code or configuration files.

---

### 3.6 External Partners

All external integrations are mediated through the Integration Framework. Circuit breakers are scoped per external dependency (separate Polly policy per gateway), so a failure in one partner does not open the circuit for others.

| Partner Type | Country Variance | Failure Mode |
|---|---|---|
| Payment Gateways | Per-country PSP (Stripe, OpenPay, Culqi, etc.) | Circuit opens → payment queued on Service Bus |
| Actuarial / UW APIs | Shared or per-country | Circuit opens → cached quote used (with disclaimer) |
| Government / Regulatory APIs | Per-country (SAT MX, DIAN CO, SII CL) | Circuit opens → async validation deferred |
| Reinsurance APIs | Shared | Circuit opens → bordereaux queued for retry |

---

### 3.7 Data Layer

| Store | Data | Design |
|---|---|---|
| **Azure Cosmos DB** | Policies, Quotes, Customer profiles | Multi-region write, Session consistency for issuance, Eventual consistency for reads |
| **Azure SQL** | Payments, Claims, Audit transactions | Geo-replication + Auto-failover groups, ACID transactions |
| **Azure Blob Storage** | Policy documents (PDF), Claim attachments | RA-GRS replication, Lifecycle policies (archive after 7 years per regulatory requirement) |
| **Azure Event Hub** | Compliance audit stream | Capture enabled → ADLS Gen2 for long-term retention and regulatory audit |

**Data residency enforcement:** Each country's Cosmos DB and SQL instances are deployed in the country's designated Azure region. Cross-region data replication is disabled for customer PII.

---

### 3.8 Observability Stack

| Tool | Purpose |
|---|---|
| **Azure Application Insights** | Distributed traces, exceptions, custom metrics per service |
| **Azure Monitor** | SLO/SLA dashboards, alerting, action groups |
| **Log Analytics Workspace** | Unified log queries (KQL) across all services and countries |
| **OpenTelemetry Collector** | Vendor-neutral trace collection; exports to App Insights and future SIEM |

**Correlation strategy:** Every request carries a `traceparent` header (W3C TraceContext). All services propagate this through async boundaries (Service Bus messages include trace context in message properties). Full end-to-end traces are visible in App Insights from Front Door to the deepest external call.

---

## 4. Integration Patterns Applied

### 4.1 Retry with Exponential Backoff and Jitter

Applied on all outbound HTTP calls to external services. Jitter prevents retry storms when multiple instances hit a recovering service simultaneously.

```
Retry delay = min(base * 2^attempt, maxDelay) + random(0, jitterMs)
```

Configured per dependency via `IntegrationOptions` in the Integration Framework.

### 4.2 Circuit Breaker

Applied per external dependency. When failure rate exceeds threshold (e.g., 50% failures in 30 seconds), the circuit opens and requests fail fast for a configured duration (e.g., 30 seconds). This prevents cascading failures when an external service is down.

States: Closed → Open → Half-Open → Closed.

Circuit breaker state changes emit telemetry events to Application Insights. Azure Monitor alerts notify the operations team within 2 minutes.

### 4.3 Idempotency

Two-layer approach:
1. **Gateway layer:** APIM injects `Idempotency-Key` header if absent.
2. **Service layer:** Policy and Payment services check Redis for the key before processing. If found, return the cached response. If not, process and store the result with a 24-hour TTL.

This ensures that network retries and client-side retries do not result in duplicate policies or double charges.

### 4.4 Bulkheads

Each external dependency has its own isolated Polly Bulkhead policy with a dedicated semaphore. A slow payment gateway cannot consume all available threads and block actuarial calls.

### 4.5 Asynchronous Messaging

Non-blocking flows use Azure Service Bus:
- Policy issuance triggers `insurance.policy.issued` → Document Service generates PDF asynchronously.
- Payment collection triggers `insurance.payment.collected` → Policy Service activates coverage asynchronously.
- Claims FNOL triggers `insurance.claim.opened` → Assessment workflow starts asynchronously.

Synchronous request-response is reserved for flows where the customer expects an immediate response (quote, policy status check).

### 4.6 Cache-Aside

Quote Service uses the Cache-Aside pattern:
1. Check Redis for cached pricing result.
2. If hit: return cached result.
3. If miss: call actuarial API, store result in Redis with TTL, return result.

Cache key = hash(productId + countryCode + riskProfileHash). TTL = 5 minutes (pricing changes are not sub-minute).

### 4.7 Outbox Pattern

Policy Service uses the Transactional Outbox pattern to guarantee that a Cosmos DB write and a Service Bus message are either both committed or both rolled back — avoiding the distributed transaction problem.

The outbox table is polled by a background worker that publishes pending events to Service Bus and marks them as published.

---

## 5. High Availability & Resilience Summary

| Failure Scenario | Mitigation |
|---|---|
| Single AKS node failure | Pod Disruption Budgets, multi-replica deployments |
| AKS cluster failure | Azure Kubernetes upgrade resilience + Front Door failover to secondary region |
| APIM primary region failure | APIM multi-region, Front Door reroutes |
| Payment gateway down | Circuit breaker opens, payment queued on Service Bus, customer notified with retry ETA |
| Actuarial API down | Circuit opens, cached quote returned with staleness disclaimer |
| Cosmos DB region failure | Multi-region write failover (automatic) |
| Azure SQL region failure | Auto-failover group promotes secondary |
| Service Bus unavailable | Application-level queue (fallback table in SQL) for critical payment events |

---

## 6. 12-Week Technical Roadmap (Greenfield)

### Workstreams
- **R** — Reliability
- **IM** — Integration Modernization
- **OO** — Observability & Operations

| Week | Workstream | Milestone | Key Deliverables |
|---|---|---|---|
| **1** | R + IM + OO | Azure Landing Zone | VNet, subnets, NSGs, AKS cluster, APIM instance, Key Vault per country, Azure DevOps pipelines, Log Analytics Workspace |
| **2** | R + IM | Foundation services | Azure AD B2C tenant, Service Bus namespace + topics, Redis (Premium), Cosmos DB + SQL (regional), Static Web Apps |
| **3** | R | Integration Framework v1 | NuGet package: Polly retry + circuit breaker + timeout + bulkhead, IOptions config, idempotency Redis store |
| **4** | R | Integration Framework v2 + Quote Service | OpenTelemetry added to framework, Quote Service deployed to AKS (stub + actuarial integration with circuit breaker) |
| **5** | IM | Policy Service | Policy issuance flow: Cosmos DB write, Outbox pattern, `insurance.policy.issued` published to Service Bus |
| **6** | IM | Payment Service | Payment collection flow: local gateway integration (circuit breaker per gateway), `insurance.payment.collected` event |
| **7** | IM | Claims Service + Notification Service | FNOL async flow via Service Bus, Notification Service consuming `policy.issued` + `payment.collected` events |
| **8** | IM | APIM policies + multi-country routing | Per-country routing policies, idempotency key injection, rate limiting, API versioning, field transformation |
| **9** | OO | Observability baseline | App Insights dashboards per service, distributed trace validation end-to-end, correlation ID in all logs |
| **10** | OO | SLO dashboards + alerting | SLO workbooks in Azure Monitor, circuit breaker alerts, DLQ depth alerts, P95 latency alerts per flow |
| **11** | R + OO | Hardening | Chaos testing in staging (kill payment gateway, kill actuarial), runbooks drafted, DLQ handling procedures |
| **12** | R + IM + OO | Production readiness | Security review, penetration test scope, load test (10x normal), go-live checklist sign-off |

### Definition of "Production Ready" (Week 12 exit criteria)
- All SLO targets met under 10x load in staging.
- Circuit breakers validated under simulated external failure.
- DLQ monitoring active with on-call runbook.
- Idempotency validated (duplicate request test for all critical flows).
- Data residency verified per country (no cross-border data in transit).
- Secrets in Key Vault only — no credentials in config files or environment variables.

---

## 7. Document History

| Version | Date | Author | Notes |
|---|---|---|---|
| 1.0 | 2026-05-11 | Technical Lead | Initial — greenfield platform, ADR-001 incorporated |
