# Prompt 07 — Technical Decision Records (TDRs)

**Used for:** TDR-001 — Integration & Architecture Decisions  
**Output:** `specs/TDR-001-integration-and-architecture-decisions.md`

---

## Prompt

```
I need to document two critical technical decisions for an InsuranceTech platform 
as formal Technical Decision Records (TDRs). These decisions were debated during 
architecture and must be traceable in the audit trail.

## TDR-1: Integration Framework — Centralized vs Decentralized

Context: 3 development squads will build microservices calling external dependencies
(ActuarialApi, PaymentGateways, PolicyRegistry). Each squad needs retry, circuit 
breaker, timeout, bulkhead, idempotency, and observability.

Three options considered:
- Option A: Centralized Platform Team — one squad owns the framework, others consume it
- Option B: Fully Decentralized — each squad implements their own resilience patterns
- Option C: Shared NuGet Package — framework published as internal NuGet, teams configure it

For each option, analyze:
1. Who owns the resilience logic?
2. What happens when a new pattern is needed?
3. What is the operational risk if one squad misconfigures retry?
4. How does observability work across squads?

Recommend one option with clear rationale. Document as a formal TDR with:
Context, Options, Decision, Rationale, Consequences (positive and negative).

## TDR-2: Event-Driven vs Synchronous for Post-Quote Workflows

Context: After a successful quote, the platform must:
- Send a quote PDF to the customer
- Notify the CRM
- Update the analytics warehouse
- Trigger actuarial reserve calculation

Options:
- Option A: All synchronous in the POST /quotes response path
- Option B: All asynchronous via Service Bus
- Option C: Hybrid — sync for customer-facing response, async for post-processing

Analyze: latency impact, failure isolation, retry semantics, observability.
Recommend one option. Document consequences including the failure scenario where 
the Service Bus message is lost vs where the HTTP response fails.

Format both as TDR-001 sections within a single document.
```

---

## Key Decisions Made

**TDR-1: Option C (Shared NuGet) selected**

Rationale:
- Option A (centralized platform) creates a bottleneck: every new dependency configuration requires a ticket to the platform team, blocking squads.
- Option B (fully decentralized) guarantees inconsistency: one squad forgets jitter, another implements CB wrong, observability dashboards show different metric names.
- Option C gives squads autonomy (they configure per dependency) while enforcing consistency (they cannot implement their own retry — they use the framework's retry). Telemetry is unified because the framework emits it, not the squad.

Negative consequence acknowledged: NuGet versioning creates coupling. If a breaking change is needed (e.g., Polly v8 API change), all squads must update at the same time. Mitigation: semantic versioning with LTS versions marked clearly.

**TDR-2: Option C (Hybrid) selected**

Decision table:
| Workflow              | Mode  | Reason                                              |
|-----------------------|-------|-----------------------------------------------------|
| Quote response        | Sync  | Customer is waiting on the HTTP response            |
| Quote PDF generation  | Async | Can take 2-5s; customer doesn't need it immediately |
| CRM notification      | Async | CRM is not customer-facing; acceptable delay        |
| Analytics warehouse   | Async | Eventual consistency acceptable for analytics       |
| Actuarial reserve     | Async | Background calculation, no customer SLA             |

Critical failure isolation: If PDF generation fails, it fails on the Service Bus consumer — the customer already has their quote. Without async, a PDF failure would return HTTP 500 to the customer even though pricing succeeded.

Negative consequence: Additional infrastructure (Service Bus topics), distributed tracing becomes essential to correlate sync→async flows across the boundary.
