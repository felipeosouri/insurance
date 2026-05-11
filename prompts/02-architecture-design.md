# Prompt 02 — Architecture Design

**Used for:** SPEC-001 — Architecture & 12-Week Roadmap  
**Output:** `specs/SPEC-001-architecture.md`, Architecture Diagrams

---

## Prompt

```
Given the constraints in SPEC-000 (InsuranceTech, multi-country, greenfield, Azure + .NET 8):

Design an end-to-end target architecture that addresses:
1. High availability (99.9–99.95% per flow)
2. Scalability for burst traffic (10x during campaigns/renewals)
3. Resilience against unreliable external dependencies
4. Multi-country deployment with data residency enforcement
5. Observability with distributed tracing across all service boundaries

For each architectural layer, explain:
- What Azure service is used and why (not just what it does, but why this service vs alternatives)
- What failure mode it addresses
- What the HA/failover strategy is

Then provide a 12-week roadmap for a GREENFIELD deployment (nothing exists yet).
The roadmap must have three workstreams: Reliability, Integration Modernization, 
Observability/Operations. Week 1 must account for infrastructure provisioning — 
do not assume Azure resources already exist.

Also decide: for async messaging, should we use Azure Service Bus or Azure Event Grid? 
Provide a formal decision with context, options, trade-offs, and consequences.
```

---

## Key Decisions Made During This Prompt

**Service Bus over Event Grid** — Event Grid lacks built-in DLQ per subscription and message sessions. In insurance, a lost `payment.collected` event means a policy that doesn't activate. Non-negotiable.

**Namespace per country on AKS** — This is the "bulkhead at infrastructure level." A memory leak in the MX namespace doesn't starve CO pods.

**Outbox Pattern on Policy and Payment** — Without it: DB committed, service crashes, SB message never published. Customer paid, no coverage. The Outbox guarantees eventual consistency.

**Cosmos DB for policies/quotes, SQL for payments/claims** — Policies are variable documents (product schema varies per country). SQL is for financials because you need ACID and auditability.

---

## Prompt Variation for Roadmap

```
The roadmap must be realistic for a team of 2-3 squads (4-5 engineers each).
Week 1 cannot have "deploy microservices" if the AKS cluster doesn't exist yet.
Define clear exit criteria for "production ready" at Week 12.
Include which Azure services are provisioned in which week and why that order matters.
```
