# TDR-001 — Technical Decision Record

**Document ID:** TDR-001  
**Status:** Accepted  
**Author:** Technical Lead  
**Created:** 2026-05-11  
**Section:** D of Technical Lead Assessment  

---

## Decision 1 — Integration Platform: Centralized vs. Decentralized

### Context

The InsuranceTech platform requires multiple microservices (Quote, Policy, Payment, Claims) to integrate with unreliable external partners: local payment gateways per country, actuarial pricing engines, government identity APIs, and reinsurance systems. As the platform scales to five countries, the number of integrations grows non-linearly. The team must decide who owns these integrations and how.

Two organizational and architectural extremes exist. A **centralized integration platform** places all integration logic under a single team or service. A **decentralized model** assigns each product team ownership of their own external connections. Both are legitimate approaches with distinct trade-offs in an InsuranceTech context.

---

### Options

**Option A — Centralized Integration Platform**  
A dedicated integration team and/or shared middleware layer (e.g., a custom integration microservice or Azure Logic Apps) mediates all external calls. Product teams route requests through this platform.

*Pros:* Consistency in resilience patterns, centralized monitoring, single place to manage credentials and circuit states, easier audit trail for regulatory compliance.  
*Cons:* The integration team becomes a bottleneck for every new external dependency. Teams cannot release independently when an integration change is needed. A failure in the central platform cascades to all product services. Organizational coupling contradicts the microservices model.

**Option B — Decentralized Team-Owned Integrations**  
Each product team implements their own integration code directly: their own retry logic, their own circuit breakers, their own logging.

*Pros:* Full team autonomy, independent release cycles, no shared infrastructure to fail.  
*Cons:* Resilience patterns are reimplemented inconsistently per team — some services will have retries, others will not. Idempotency bugs will appear in Payment or Policy issuance when implemented by different engineers with different interpretations. Observability is fragmented: no correlation across services. In an insurance company where regulatory audits require end-to-end traceability, this is a compliance risk.

**Option C (Selected) — Shared Framework, Team-Owned Configuration**  
A reusable integration framework (`InsuranceTech.Integration` NuGet package) encapsulates all resilience, tracing, and idempotency concerns. Product teams consume the package and own only their configuration (which dependency, what retry settings, what circuit breaker thresholds). No central service mediates calls at runtime.

---

### Decision

**Option C is adopted.**

The `InsuranceTech.Integration` NuGet library provides the integration platform without centralizing the runtime path. Teams retain autonomy over their dependencies and release cycles. Consistency is enforced at the library level, not by organizational gatekeeping.

This approach is analogous to how shared observability SDKs work: you don't route all logs through a central service — you give every team the same SDK and let them instrument independently.

---

### Consequences

**Positive:**
- Resilience patterns (retry, circuit breaker, bulkhead, idempotency) are consistent across all services by construction — not by convention.
- A single upgrade to the NuGet package propagates improvements to all services.
- OpenTelemetry tracing is uniform: end-to-end traces are visible across all service boundaries.
- No single runtime bottleneck. A failure in one service's integration does not affect others.
- Teams can onboard new external dependencies without waiting for a central team.

**Negative / Trade-offs:**
- Teams must adopt the package and cannot bypass it. Requires governance (enforced via PR review and ADR process).
- Package version drift is a risk: if teams pin old versions, they miss resilience improvements. Mitigation: Dependabot + mandatory upgrade policy for minor versions within 4 weeks.
- The framework does not replace APIM for cross-cutting concerns (auth, rate limiting, routing). Both are required.

---
---

## Decision 2 — Architecture: Event-Driven vs. Synchronous Request-Response for Critical Flows

### Context

InsuranceTech has critical flows where the right communication style is non-obvious. Policy issuance, payment collection, and claims FNOL each have different latency tolerance, consistency requirements, and downstream side-effects. Defaulting to one style across all flows would either introduce unnecessary latency for customers or create dangerous synchronous coupling for long-running operations.

The team must define when to use asynchronous event-driven messaging (Azure Service Bus) versus synchronous request-response (REST over HTTPS).

---

### Options

**Option A — Synchronous Request-Response for all flows**  
Every operation is a blocking HTTP call. The client waits for the full outcome before receiving a response.

*Pros:* Simple to reason about, straightforward error handling, easy to test.  
*Cons:* Long-running operations (document generation, reinsurance notification, fraud screening) block the customer-facing response. If any downstream service is slow, the entire chain degrades. Policy issuance triggering 5 sequential synchronous calls creates a cascade: one slow service fails the entire transaction for the customer.

**Option B — Event-Driven for all flows**  
Every operation publishes an event. Outcomes are eventually consistent. Clients poll or receive webhooks.

*Pros:* Full decoupling, maximum resilience, no synchronous chains.  
*Cons:* Customers expect immediate confirmation when purchasing a policy or making a payment. "Your policy will be issued eventually" is unacceptable for a direct channel. Debugging event chains is harder. Idempotency and ordering complexity increases.

**Option C (Selected) — Synchronous for customer-facing responses, event-driven for post-processing**  
The synchronous path returns a response to the customer as soon as the core transaction is committed. Downstream effects (document generation, notifications, reinsurance events, fraud screening) are triggered asynchronously via Service Bus.

---

### Decision

**Option C is adopted.** The boundary is defined by the customer's reasonable wait expectation and the transaction's atomicity requirement.

| Flow | Style | Rationale |
|---|---|---|
| Quote computation | Synchronous | Customer expects instant premium estimate |
| Policy issuance (core commit) | Synchronous | Customer needs immediate confirmation; Cosmos DB write is atomic |
| Post-issuance side-effects | Async (Service Bus) | PDF generation, notification, reinsurance — non-blocking |
| Payment collection | Synchronous | Financial transaction requires immediate outcome |
| Post-payment effects | Async (Service Bus) | Policy activation, receipt email — non-blocking |
| Claims FNOL acknowledgment | Synchronous | Customer needs confirmation that claim was received |
| Claims assessment workflow | Async (Service Bus) | Long-running, multi-step, may involve human review |
| Notification delivery | Async (Service Bus) | Best-effort, non-critical to primary flow |

The Transactional Outbox pattern bridges the two styles for Policy and Payment services: the core transaction commits atomically to the database, and the outbox worker publishes events to Service Bus as a separate step. This guarantees that the event is eventually published even if the service crashes after the database commit.

---

### Consequences

**Positive:**
- Customers receive immediate, deterministic responses for all purchase and payment flows.
- Post-processing failures (e.g., PDF generation timeout) do not fail the policy issuance.
- Each downstream service processes at its own pace via Service Bus, independently scalable.
- Dead Letter Queues capture failed post-processing events for operational recovery without impacting the customer.

**Negative / Trade-offs:**
- Developers must understand the dual-write problem and apply the Outbox pattern correctly for Policy and Payment services. This adds implementation complexity and requires the background outbox worker to be operational.
- Eventual consistency in post-issuance steps means a customer may receive their policy PDF 30 seconds after purchase rather than instantly. This must be communicated clearly in the UX ("Your policy is active. Your documents will arrive by email within a few minutes.").
- Debugging a failed asynchronous flow requires correlating events across Service Bus, DLQ, and multiple service logs. Mitigated by W3C TraceContext propagation through Service Bus message properties.

---

## Document History

| Version | Date | Author | Notes |
|---|---|---|---|
| 1.0 | 2026-05-11 | Technical Lead | Initial — covers both TDR comparisons required by Section D |
