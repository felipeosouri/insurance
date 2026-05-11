# SPEC-000 — Project Context & Constraints

**Document ID:** SPEC-000  
**Status:** Approved  
**Author:** Technical Lead  
**Created:** 2026-05-11  
**Last Updated:** 2026-05-11  

---

## 1. Purpose

This document captures the starting context, business drivers, constraints, and non-functional requirements for the InsuranceTech Multi-Country Digital Direct Channel platform. It serves as the foundational reference for all subsequent architecture decisions, specs, and implementation work.

---

## 2. Business Context

The organization is an InsuranceTech company operating across multiple Latin American countries. The business is building a Digital Direct Channel — a platform that allows end customers and brokers to quote, purchase, manage, and claim insurance policies entirely online, without agent intermediation.

**Current state:** Greenfield. No existing platform is deployed. This is a net-new build.

**Strategic drivers:**
- Reduce policy issuance time from days (manual/agent-assisted) to under 3 minutes online.
- Enable multi-country expansion with minimal re-engineering per new market.
- Integrate with unreliable third-party systems (actuarial engines, payment gateways, government identity APIs) without impacting end-user experience.
- Comply with per-country insurance and data regulations (data residency, audit trails).

---

## 3. Core Business Flows

The following flows are in scope and drive all architectural decisions:

| Flow | Description | Criticality |
|---|---|---|
| **Quote** | Customer provides risk data → system returns premium estimate | High — high volume, latency-sensitive |
| **Policy Issuance** | Customer accepts quote → policy is created, document generated, payment collected | Critical — exactly-once, money involved |
| **Premium Payment** | Recurring or one-time payment collection via local payment gateways | Critical — financial transaction |
| **Claims (FNOL)** | First Notice of Loss — customer reports a claim | High — SLA-bound, async processing |
| **Policy Management** | Endorsements, cancellations, renewals | Medium |
| **Notifications** | Emails, SMS, push for policy lifecycle events | Low — best effort |

---

## 4. Multi-Country Scope

Initial target countries: Mexico (MX), Colombia (CO), Chile (CL), Peru (PE), Argentina (AR).

**Per-country variability:**
- Tax/identity field requirements (RFC in MX, RUT in CO/CL, RUC in PE).
- Local payment gateway integrations (each country has preferred PSPs).
- Insurance regulatory APIs (local government validations).
- Data residency: policy and customer data must remain within the country's Azure region.
- Product catalog and pricing rules differ per country.

**Shared across countries:**
- Core microservices codebase.
- Integration framework.
- Observability stack.
- CI/CD pipelines.

---

## 5. Non-Functional Requirements

### 5.1 Availability
| Service | Target SLA |
|---|---|
| Quote API | 99.9% monthly |
| Policy Issuance | 99.95% monthly |
| Payment Processing | 99.95% monthly |
| Claims FNOL | 99.9% monthly |

### 5.2 Performance
| Flow | Target (P95) |
|---|---|
| Quote response | < 2 seconds |
| Policy issuance (end-to-end) | < 5 seconds |
| Payment confirmation | < 4 seconds |
| Claims FNOL acknowledgment | < 2 seconds (async processing allowed) |

### 5.3 Scalability
- Burst capacity: 10x normal load during marketing campaigns or renewal seasons.
- Services must scale independently (no monolith scaling).

### 5.4 Resilience
- No single point of failure in the critical path.
- External dependency failure (payment gateway, actuarial API) must not cause full service outage.
- Exactly-once semantics for policy issuance and payment collection.

### 5.5 Security
- All data in transit: TLS 1.2+.
- All data at rest: AES-256 (Azure-managed keys, Key Vault for secrets).
- Authentication: OAuth2 / OIDC via Azure AD B2C.
- PCI-DSS considerations for payment flows (no raw card data stored).

### 5.6 Observability
- Distributed tracing across all services (W3C TraceContext).
- Structured logging with correlation IDs.
- SLO dashboards per country and per flow.
- Alerting within 2 minutes of circuit breaker opening.

---

## 6. Constraints

| Constraint | Detail |
|---|---|
| Cloud provider | Azure only (enterprise agreement in place) |
| Language/runtime | C# / .NET 8 for all backend services |
| Greenfield | No legacy systems to integrate or migrate |
| Timeline | 12-week initial delivery to production-ready baseline |
| Team | Assumed: 2–3 squads of 4–5 engineers each |

---

## 7. Assumptions

1. Azure subscription and billing accounts are provisioned before Week 1.
2. Azure AD B2C tenant is available for identity management.
3. Third-party API credentials (payment gateways, actuarial) will be provided by business stakeholders before integration workstream begins (Week 7).
4. Each country is treated as an independent deployment unit (namespace or resource group) sharing the same codebase.
5. CI/CD tooling: Azure DevOps (pipelines, repos, boards).

---

## 8. Out of Scope (v1)

- Back-office / operations portal (internal claim handlers, underwriters).
- Reinsurance bordereaux automation (API integration planned, bulk file exchange deferred).
- AI/ML-based fraud detection (future roadmap).
- Native mobile app development (web-responsive first; native apps Phase 2).

---

## 9. Document History

| Version | Date | Author | Notes |
|---|---|---|---|
| 1.0 | 2026-05-11 | Technical Lead | Initial creation — greenfield kickoff |
