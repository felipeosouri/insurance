# Prompts — Spec-Driven Development Process

This folder documents the prompts and reasoning chain used to develop this solution following a **spec-driven approach**. Each prompt was used to think through a specific problem domain before producing any artifact (document or code).

The approach follows this principle: **define before build**. A spec or decision record is written first. The implementation only starts once the spec is approved. This produces a traceable, auditable development process.

## Prompt Categories

| File | Purpose |
|---|---|
| `01-business-context.md` | Establishing constraints and non-functional requirements |
| `02-architecture-design.md` | Designing the Azure architecture layer by layer |
| `03-messaging-decision.md` | Deciding Service Bus vs Event Grid |
| `04-integration-framework.md` | Designing the framework contract before coding |
| `05-resilience-pipeline.md` | Reasoning through Polly pipeline order |
| `06-idempotency-design.md` | Designing the Redis idempotency store |
| `07-demo-service.md` | Specifying failure scenarios before implementation |
| `08-tdr-decisions.md` | Framing the Technical Decision Records |

## How These Prompts Were Used

Each prompt was used with an AI assistant to:
1. Think through the problem domain with domain-specific constraints (InsuranceTech, multi-country, financial transactions).
2. Identify risks and trade-offs before committing to an implementation.
3. Produce a specification document that was reviewed before any code was written.
4. Generate implementation that satisfies the previously written spec.

This approach mirrors how senior engineers work: the design document precedes the code, and the code is validated against the design.
