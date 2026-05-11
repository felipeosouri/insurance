# ADR-001 — Async Messaging Platform: Azure Service Bus vs Azure Event Grid

**Document ID:** ADR-001  
**Status:** Accepted  
**Author:** Technical Lead  
**Created:** 2026-05-11  
**Deciders:** Technical Lead, Architecture Review  

---

## Context

The InsuranceTech platform requires an asynchronous messaging backbone to decouple critical flows (policy issuance, payment processing, claims FNOL) from synchronous request-response cycles. This prevents upstream latency from cascading into user-facing failures and enables reliable, exactly-once processing of financial and insurance transactions.

Two Azure-native options were evaluated: **Azure Service Bus** and **Azure Event Grid**.

---

## Options Considered

### Option A — Azure Service Bus

A fully managed enterprise message broker with queues and topics (pub/sub). Designed for high-reliability command and workflow messaging.

**Strengths relevant to this system:**
- **Dead Letter Queue (DLQ) per subscription:** Failed messages are quarantined, not lost. This is non-negotiable for payment and policy events.
- **Duplicate detection (deduplication window):** Built-in exactly-once support at the broker level, complementing the application-level idempotency key strategy.
- **Message sessions:** Enables ordered, exclusive processing per entity (e.g., all events for policy POL-MX-00123 processed in sequence by one consumer). Critical for policy state machine transitions.
- **Long TTL and message deferral:** Supports retry scenarios where a consumer needs to defer processing (e.g., waiting for an external API to recover).
- **Pull model:** Consumers control their own processing rate — critical for payment processing where backpressure is required during gateway outages.
- **KEDA integration:** Azure Kubernetes Service can autoscale consumers based on Service Bus queue depth.

**Weaknesses:**
- Higher cost than Event Grid for very high-volume, low-value events.
- Not optimized for sub-second fan-out to many subscribers.

---

### Option B — Azure Event Grid

A fully managed event routing service optimized for reactive, event-driven architectures. Designed for high-throughput fan-out of lightweight events.

**Strengths:**
- Near real-time delivery (sub-second).
- Native integration with Azure services (Blob Storage, Resource Manager events).
- Simple HTTP webhook push to many subscribers.
- Lower cost per event at high volumes.

**Weaknesses relevant to this system:**
- **No built-in DLQ per topic/subscription** (dead-lettering requires custom logic with Storage Queue).
- **No message sessions / ordering guarantees.** Events from the same source may arrive out of order at different subscribers.
- **No deduplication at broker level.** Idempotency must be handled entirely by the consumer.
- **Push model:** The broker pushes to consumers; if a consumer is overwhelmed, retry storms can occur.
- **24-hour max retry period:** After 24 hours, events are dropped. Unacceptable for a payment event waiting for a gateway to recover.
- No native support for long-lived deferred processing.

---

## Decision

**Azure Service Bus is selected as the primary async messaging backbone.**

Event Grid is **not** used for business-critical flows. It may be used in future phases for internal infrastructure events (e.g., "policy document PDF was stored in Blob → trigger thumbnail generation") where loss is acceptable and ordering is irrelevant.

---

## Rationale

In insurance, message loss and duplicate processing have direct financial and regulatory consequences:

- A duplicate `payment.collected` event → double charge to the customer.
- A lost `policy.issued` event → customer paid but has no active policy.
- Out-of-order `policy.cancelled` → `policy.reinstated` events → policy incorrectly active.

Service Bus addresses all three failure modes natively. Event Grid does not. The performance advantage of Event Grid (sub-second fan-out) does not justify the reliability risk in this domain.

---

## Topic Design

| Topic | Publisher | Subscribers |
|---|---|---|
| `insurance.policy.issued` | Policy Service | Notification Service, Document Service, Reinsurance Service |
| `insurance.policy.cancelled` | Policy Service | Notification Service, Billing Service |
| `insurance.payment.collected` | Payment Service | Policy Service, Notification Service |
| `insurance.payment.failed` | Payment Service | Policy Service, Notification Service |
| `insurance.claim.opened` | Claims Service | Assessment Service, Notification Service, Fraud Service (future) |

Each topic has a **Dead Letter Queue** subscription monitored by the operations team via Azure Monitor alerts.

---

## Consequences

**Positive:**
- Guaranteed delivery with DLQ safety net on all financial and policy events.
- Exactly-once semantics achievable via deduplication ID + application-level idempotency key.
- Ordered processing per policy entity via message sessions.
- Scales with demand via KEDA-based AKS autoscaling.

**Negative / Trade-offs:**
- Service Bus is more expensive than Event Grid per million messages (~$0.08/M vs ~$0.006/M for Event Grid at standard tier). Acceptable given transaction volumes and financial risk profile.
- Developers must handle session-aware consumers correctly to avoid session lock contention. This will be enforced via the Integration Framework (SPEC-002).

---

## Review Date

Revisit if monthly message volume exceeds 500M/month per country, at which point Premium tier pricing and partitioning strategy should be re-evaluated.

---

## Document History

| Version | Date | Author | Notes |
|---|---|---|---|
| 1.0 | 2026-05-11 | Technical Lead | Initial decision — greenfield platform |
