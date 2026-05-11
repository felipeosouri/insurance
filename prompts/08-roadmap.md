# Prompt 08 — 12-Week Greenfield Roadmap

**Used for:** SPEC-001 — Section 6 (Implementation Roadmap)  
**Output:** `specs/SPEC-001-architecture.md` (Roadmap section)

---

## Prompt

```
Design a realistic 12-week greenfield deployment roadmap for an InsuranceTech 
multi-country platform on Azure.

Critical constraint: NOTHING is deployed. No AKS cluster, no APIM, no databases,
no CI/CD pipelines, no monitoring. Week 1 must start from zero.

The team is 2-3 squads of 4-5 engineers each. One squad focuses on infrastructure,
one on integration framework, one on demo service / business flows.

The roadmap must have three parallel workstreams:
- Workstream 1: Reliability & Infrastructure
- Workstream 2: Integration Modernization  
- Workstream 3: Observability & Operations

For each week, answer:
1. What is the exit criteria? (Not "set up AKS" but "AKS cluster passes load test at 200 RPS")
2. Which Azure resources are provisioned THIS week (and why this order)?
3. What is the dependency chain? (i.e., what must exist before this can start?)
4. What is the risk if this week slips?

Hard rules:
- Week 1-2: ONLY infrastructure provisioning (Landing Zone). No application code in production.
- Week 3: First deployment to non-production (dev/staging) only.
- Week 8: Feature freeze for Week 10 production readiness.
- Week 12: Production Ready — define what "production ready" means with concrete criteria.

Also define: what are the top 3 risks that could cause this roadmap to fail, 
and what is the mitigation for each?
```

---

## Key Insights Produced

**Why Infrastructure-First (Weeks 1-2)?**
The most common failure pattern in greenfield cloud projects: engineers start writing application code before the infrastructure is ready, then spend weeks "integrating" into infrastructure that isn't finished. The 12-week plan front-loads infrastructure so Week 3+ can deploy to a stable environment.

**Why Feature Freeze at Week 8?**
Production deployments need time for security review, penetration testing, compliance validation (especially for insurance/financial), and operational runbooks. Two weeks of scope creep after Week 8 = a failed Week 10 cutover.

**Azure provisioning order (simplified):**
```
Week 1: Landing Zone (VNet, subnets, NSGs, Log Analytics workspace, Key Vault)
Week 2: AKS cluster + APIM + Azure Front Door + Service Bus (standard tier)
Week 3: Cosmos DB + Azure SQL (per-country) + Redis Cache
Week 4: CI/CD pipelines (GitHub Actions → Azure Container Registry → AKS)
Week 5-6: Application deployments to staging + load testing
Week 7-8: Chaos engineering + circuit breaker validation
Week 9-10: Security review + penetration testing + compliance
Week 11: Production cutover (blue/green deployment)
Week 12: Monitoring, runbooks, on-call rotation established
```

**Top 3 Risks:**
1. **AKS + APIM provisioning takes longer than expected** (Azure quota limits, policy gates)
   - Mitigation: Submit quota increase requests in Week 0; provision dev environment first.
   
2. **Per-country data residency configuration is under-estimated**
   - Mitigation: Validate Cosmos DB geo-replication + SQL server per region in Week 2, not Week 6.
   
3. **External API (ActuarialApi) not available in non-production environments**
   - Mitigation: Build mock/stub service in Week 1; resilience framework works against mock first.

**Definition of "Production Ready" (Week 12):**
- All 5 failure scenarios pass automated tests
- Circuit breaker trips and recovers in < 35 seconds under load
- P95 latency < 800ms at 200 RPS sustained for 30 minutes
- Zero data loss on Service Bus under consumer failure (DLQ validated)
- Distributed trace visible end-to-end in Application Insights
- Runbook executed successfully by on-call engineer who was not involved in build
- Security penetration test passed (or all critical findings remediated)
