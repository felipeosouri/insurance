# Prompt 01 — Business Context & Constraints

**Used for:** SPEC-000 — Project Context & Constraints  
**Output:** `specs/SPEC-000-project-context.md`

---

## Prompt

```
We are building a greenfield InsuranceTech platform for a multi-country Digital Direct Channel 
serving Mexico, Colombia, Chile, Peru, and Argentina.

Before writing any architecture or code, help me define:

1. The core business flows and their criticality (financial impact if they fail)
2. Non-functional requirements: availability SLAs, latency P95 targets, scalability needs
3. Multi-country constraints: data residency, regulatory variability, per-country payment systems
4. Technical constraints: Azure only, C# / .NET 8, greenfield (nothing deployed)
5. What is explicitly out of scope for version 1

Format this as a formal specification document (SPEC-000) that will serve as the 
foundation for all subsequent architectural decisions. Be specific about numbers — 
avoid vague statements like "high availability". Use concrete SLAs.

For each business flow, identify: what happens if it fails, what the financial/regulatory 
consequence is, and what that implies for the technical design.
```

---

## Key Insights Produced

- Policy Issuance and Payment are "Critical — exactly-once" because a duplicate = double charge or duplicate active policy.
- Claims FNOL requires immediate acknowledgment (< 2s) but the assessment workflow can be async.
- Data residency is a hard constraint per country — Cosmos DB and SQL must be deployed per-region, not shared.
- The 12-week timeline for a greenfield project must start with infrastructure (Landing Zone) before application code — skipping this is the most common project failure.

---

## Why This Prompt Matters

Starting with business context prevents a common mistake: designing a technically elegant solution that doesn't match the actual problem. Knowing that payment failures have financial consequences is what drives the Outbox Pattern and idempotency requirements — not just generic "best practices."
