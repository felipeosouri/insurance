# Prompt 05 — Idempotency Store Design

**Used for:** SPEC-002 — Section 4 (Idempotency)  
**Output:** `src/InsuranceTech.Integration/Idempotency/RedisIdempotencyStore.cs`

---

## Prompt

```
Design the idempotency store for an InsuranceTech integration framework.

Context:
- Insurance payments must be exactly-once. A duplicate POST /payments could 
  result in double-charging a customer or issuing two active policies.
- The store uses Redis as the backend.
- Callers pass an optional Idempotency-Key header (UUID format).

Answer these questions before writing any implementation:

1. What is the race condition that naive idempotency implementations miss?
   Describe the exact sequence of events where two concurrent identical requests 
   both execute, defeating idempotency.

2. How does Redis's NX flag (When.NotExists in StackExchange.Redis) solve this?
   Explain why this is an atomic operation and why that matters.

3. Should the idempotency store cache ALL responses, or only some?
   Specifically: should it cache 5xx responses? Should it cache 429?
   Explain the consequence of caching vs not caching each type.

4. When a cached response is returned, what should the response look like?
   Should the HTTP status code be the same? Should there be any indicator 
   that this is a replayed response?

5. What should the TTL be for cached responses? What factors drive this decision?

6. What happens if the upstream call succeeds but the Redis write fails?
   Is the result idempotent? What is the acceptable behavior?

7. Design the IIdempotencyStore interface. What method signature makes sense?

8. How should the idempotency key be structured in Redis? 
   Should it be namespaced per dependency? Why?

Constraint: Implementation uses StackExchange.Redis 2.x in .NET 8.
```

---

## Key Insights Produced

**The Race Condition (without NX):**
```
T=0ms  Request A: GET redis key → miss (not found)
T=1ms  Request B: GET redis key → miss (not found)  ← both see empty cache
T=2ms  Request A: calls upstream → 200 OK
T=3ms  Request B: calls upstream → 200 OK           ← DUPLICATE EXECUTION
T=4ms  Request A: SET redis key = responseA
T=5ms  Request B: SET redis key = responseB         ← last writer wins, A's response lost
```

**NX Solves It Atomically:**
Redis `SET key value NX` is a single atomic server-side operation. Only ONE client wins the SET. The other receives `false`. This collapses the GET+SET race into a single atomic step for the initial registration.

**What to cache:**
- ✅ 2xx — Success responses: safe to cache and replay
- ✅ 4xx (except 429) — Client errors are deterministic; same input will always produce same 4xx
- ❌ 5xx — Transient failures; the same request might succeed on retry. Caching a 500 would permanently break the operation.
- ❌ 429 — Rate limit is not a response to the request content; it's a server state. Caching it would block future legitimate retries.

**Interface design:**
```csharp
Task<IdempotencyResult> GetOrCreateAsync(
    string key,
    Func<CancellationToken, Task<HttpResponseMessage>> execute,
    TimeSpan ttl,
    CancellationToken ct = default);

record IdempotencyResult(HttpResponseMessage Response, bool WasReplayed);
```

**Redis key namespace:**
`idempotency:{dependencyName}:{callerProvidedKey}` — prevents key collisions across dependencies using the same idempotency key value.

**If Redis write fails after upstream success:**
The response is still returned to the caller (success). On a duplicate request with the same key, the second call will execute again (no cached result). This is acceptable — the alternative (failing the entire request because Redis is down) is worse. Document this as a known limitation: idempotency degrades gracefully when Redis is unavailable, not catastrophically.

**TTL driving factors:**
- Must be longer than the retry window a client would use (e.g., if client retries for 60s, TTL must be > 60s)
- Insurance context: 24 hours for payment operations, 1 hour for quotes
- Shorter TTL wastes protection; longer TTL wastes Redis memory
