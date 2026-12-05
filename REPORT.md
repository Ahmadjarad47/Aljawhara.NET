# Aljawhara.NET — Online Backend Test Report

**Target** `https://api.aljawharaplus.com` (live **production**; single Kestrel behind nginx, one PostgreSQL 18, Zabbix alerting)
**Date** 2026-11-19
**Authorized by** system owner (this engagement only). No systems other than the target domain were touched.
**Method** Black-box live probing (read-only + rate-limited) combined with white-box review of the local checkout at `D:\FreeLance\Ecom.taani\after`.

> **Production safety note.** Because the target is live and serves real customers, all live testing was read-only or low-rate. The brute-force/rate-limit probe used a **non-existent** email so no real account could be locked out. Authenticated tests used owner-supplied admin + user accounts with exactly one successful login each (no failed-login/brute-force against them). The **only write** performed was a no-op profile update that re-set the user's existing username to the same value to prove over-posting is ignored — the account was left unchanged. The super-admin account was never modified. The only work **not** done is a true 10→500 VU stress test (blocked by the rate limiter — see §6).

---

## 1. Executive summary

The deployed backend is in **good security health**. Every control I could test live from an unauthenticated position is correctly enforced in production: object-level authorization on orders, admin authentication, CORS allow-listing, auth rate limiting, TLS, security headers, and error hygiene. The large prior source-level audit (AS-01…AS-13 in `security-audit/`) appears to be reflected in the running system where observable.

The authenticated authorization layer (tested live with real admin + user tokens) is equally strong: JWT forgery (alg:none, tampered-claim, empty-secret) is rejected, role escalation is blocked (user→admin = 403), cross-user IDOR on addresses and orders returns 404, responses leak no password hash/token, and mass-assignment of privilege fields is ignored. **No confidentiality or integrity issue was found.**

The issues found are **availability/efficiency and hygiene**, not confidentiality or integrity breaches:

- **1 Medium** — the default product listing ignores pagination and returns the entire catalog (581 products, 347 KB) on every unfiltered load.
- **3 Low / Informational** — weak minimum password length, a request DTO that accepts fields it then ignores, and an `nginx` server banner.

A true 10→500 VU stress test **cannot be run from a single source**: the per-IP rate limit (100 req/min) caps one origin at exactly 100 successful requests/minute. That is excellent DoS resistance, but it means Phase 4 capacity testing needs the rate limit temporarily raised for a known test IP, or a maintenance window (see §6).

---

## 2. Scope & authorization

| Item | Value |
| --- | --- |
| In scope | `api.aljawharaplus.com` only |
| Environment | Production (live) |
| OpenAPI/Swagger | Not exposed in production (`/swagger`, `/openapi` → 404) — inventory built from source |
| Writes performed | One no-op profile update (same username, to prove over-posting is ignored); account unchanged |
| Accounts used | Owner-supplied admin (`super.admin@…`) + user (`ahmad…`); one successful login each, no lockout risk incurred |
| Destructive tests | None |

---

## 3. Phase 1 — Endpoint inventory (recon)

Routes extracted from `Ecom.API/Controllers/*.cs`. "Auth" = required identity; BOLA guard = `CanAccessOrderAsync` (owner / guest-token / admin).

### Public / anonymous

| Endpoint | Method | Auth | Notes / Risk |
| --- | --- | --- | --- |
| `/health` | GET | none | DB health; 200 live |
| `/api/products` | GET | none | **Unbounded on unfiltered path (F-01)** |
| `/api/products/{id}` | GET | none | 404 on missing |
| `/api/products/{id}/ratings` | GET | none | Public reviews |
| `/api/products/featured`, `/category/{id}`, `/subcategory/{id}`, `/in-stock`, `/out-of-stock`, `/low-stock`, `/{id}/stock`, `/{id}/related` | GET | none | Catalog reads |
| `/api/categories`, `/{id}`, `/subcategories`, `/{id}/subcategories`, `/subcategories/{id}` | GET | none | Catalog reads |
| `/api/carousels` + `customer-satisfaction`, `latest-third-reviews`, `categories-with-images` | GET | none | Storefront content |
| `/api/coupons`, `/active`, `/{id}`, `/code/{code}` | GET | none | Coupon reads (public filtered per AS-04) |
| `/api/coupons/validate` | POST | none | Read-only validation |
| `/api/shipping` | GET | none | Shipping config |
| `/api/visitors/track` | POST | none | Analytics beacon |
| `/api/orders/{id}` + `/number/{n}`, `/{id}/payment-status`, `/{id}/transactions`, `/{id}/invoice-payment` | GET | **BOLA guard** | Owner/guest-token/admin only — **404 to others (verified live)** |
| `/api/orders` | POST | none | Guest/user checkout; server-priced |
| `/api/orders/{id}/cancel`, `/payment`, `/payment-attempts`, `/payment-link` | POST/PUT | BOLA guard | |
| `/api/orders/webhook/sadad-paid` | POST | none | 16 KB cap; opaque trigger only |
| `/api/orders/payment-callback` | GET | none | Numeric `invoice_id` only; no redirect |
| `/api/Auth/register`, `/login`, `/verify`, `/resend-verification`, `/forgot-password`, `/reset-password`, `/refresh-token`, `/contact` | POST | none | Rate-limited (§5) |
| `/api/Auth/isAuth` | GET | none | |

### Authenticated (user)

| Endpoint | Method | Auth | Notes |
| --- | --- | --- | --- |
| `/api/Auth/me`, `/me/username`, `/me/phone`, `/change-password`, `/logout` | GET/PUT/POST | user | No sensitive exposure; over-posting ignored (verified) |
| `/api/Auth/addresses` (+`/{id}`, POST, PUT, DELETE) | * | user | IDOR blocked — others → 404 (verified) |
| `/api/orders/my-orders` | GET | user | Scoped to JWT subject |
| `/api/transactions/my` | GET | user | Properly paginated; scoped to subject (verified) |
| `/api/products/if-rating-return-it`, `/{id}/ratings` (POST) | GET/POST | user | Review eligibility (AS-10) |
| `/api/coupons/my-coupons` | GET | user | |

### Admin (`Admin` role)

| Area | Routes | Auth |
| --- | --- | --- |
| Auth/users | `/api/admin/Auth/*` (users, user addresses CRUD) | Admin — **401 to anon (verified)** |
| Dashboard/Health/Monitoring | `/api/admin/dashboard/*`, `/health/*`, `/monitoring/*` | Admin — **401 verified** |
| Catalog | `/api/admin/products/*`, `/categories/*`, `/carousels/*`, `/coupons/*` | Admin — **401 verified** |
| Orders/Transactions/Shipping | `/api/admin/order/*`, `/transaction/*`, `/shipping/*` | Admin — **401 verified** |

---

## 4. Findings table

| # | Finding | Severity | Endpoint | Proof | Fix |
| --- | --- | --- | --- | --- | --- |
| F-01 | Default product listing ignores pagination, returns whole catalog | **Medium** | `GET /api/products` (no filters) | `pageSize=1` and `pageSize=100000` both return **581 items / 347 KB**; source calls `GetAllProductsAsync()` on the unfiltered path, ignoring `pageNumber`/`pageSize` | Always page server-side; clamp `pageSize` to a max (e.g. 100); never return the full table |
| F-02 | Weak minimum password length (6) | Low | `POST /api/Auth/register` | `RegisterDto.Password` = `[StringLength(100, MinimumLength=6)]` | Raise to ≥8–12; enforce via Identity `PasswordOptions` too |
| F-03 | Checkout DTO accepts ignored client fields | Low/Info | `POST /api/orders` | `OrderItemCreateDto` exposes `Price`, `Name`, `Image`; server **recomputes from DB** (not exploitable) but shape invites price-tampering attempts & confusion | Drop the ignored fields from the input DTO |
| F-04 | Server banner disclosed | Low/Info | all responses | `Server: nginx` | Suppress or genericize the banner in nginx |

### Verified-secure (no finding)

| Control | Result |
| --- | --- |
| BOLA/IDOR on orders (anon) | `GET /api/orders/{1,2,3,5,10,50,100}` and sub-resources all **404** live |
| BOLA/IDOR on orders (authenticated non-owner) | user owns `107/108` → 200; every other id (`1,2,3,5,50,109`) → **404** |
| IDOR on addresses (authenticated) | user owns `70` → 200; `69,71,1,2,3,9999` → **404** |
| Role escalation | user token → `/api/admin/dashboard/summary` = **403**; admin token = **200** |
| JWT forgery (live) | alg:none → **401**, tampered role claim → **401**, empty-secret re-sign → **401**, valid token → 200 |
| JWT hardening (source) | `ValidAlgorithms=[HS256]` (pins alg — blocks alg:none / RS256→HS256 confusion), `ClockSkew=0`, issuer/audience/lifetime validated, `OnTokenValidated` checks server-side session is active (revocation) |
| Excessive data exposure | `/me`, `/addresses`, `/my-orders`, `/transactions/my` — no hash/token/secret/salt field in any response |
| Mass assignment (live) | over-posting `role:Admin, isAdmin:true, id:<other>` to `PUT /me/username` → ignored; user stayed role-less, 403 on admin, username unchanged |
| Admin endpoints vs anon | all **401** live |
| CORS | evil origin **not** reflected; credentials only for `https://aljawharaplus.com` |
| Auth rate limiting | **429** fires after 20 logins/5 min (verified live); register 10/5 min, refresh 40/min, contact 3/10 min, global 100/min |
| TLS | 1.0/1.1 rejected; 1.2/1.3 with ECDHE-RSA-AES256-GCM / TLS_AES_256_GCM |
| Security headers | CSP, HSTS (1y + subdomains), `nosniff`, `X-Frame SAMEORIGIN`, Referrer-Policy, `Cache-Control: no-store` on all responses |
| Error handling | RFC 9110 ProblemDetails, consistent shape + traceId, **no stack traces** (verified via malformed JSON & type confusion) |
| Price tampering | client `Price` ignored; `subtotal` recomputed from `product.newPrice` |
| Mass assignment | `RegisterDto` has no role/admin field; `OrderCreateDto` has no total/subtotal |
| Idempotency | hashed `Idempotency-Key` + DB uniqueness; replay returns existing order |
| Concurrency | execution-strategy transaction, conditional `ReduceProductStockAsync`, atomic coupon reservation, `checked()` qty sum |
| Payment webhook/callback | opaque 200/400/503, 16 KB cap, numeric-only input, no SSRF/redirect, cannot fake "paid" |
| Dependencies | `dotnet list package --vulnerable --include-transitive` → **0 vulnerable** across all 4 projects |
| Secrets in config | tracked `appsettings.json` secret values are empty (env-injected) — AS-01 remediation reflected in source |

---

## 5. Phase 2/3 details

**Rate-limit policy (`ApiServiceExtensions.cs`):** global 100/min per IP (anon) or per user; `auth-login` 20/5min, `auth-issue` 10/5min, `auth-verify` 20/5min, `auth-refresh` 40/min, `contact` 3/10min. `OnRejected` → 429. Live-confirmed on login.

**Data validation:** malformed JSON and type-confused input (`{"code":12345,"orderTotal":"abc"}`) both return clean 400 ProblemDetails; no internal detail leaked beyond standard field-validation messages.

**Login hardening:** `LoginAsync` requires `EmailConfirmed`, checks `IsActive` and `LockoutEnd`, and calls `AccessFailedAsync` on bad password (account lockout) — this is why self-registration/real-account testing was avoided.

---

## 6. Phase 4 — Load baseline & the rate-limit constraint

Measured from a single source IP, read-only public GETs.

| Scenario | Result |
| --- | --- |
| Smoke: 10 workers × 30 s | 100× **200**, 348× **429** — limiter capped throughput at exactly 100/min |
| Success-only latency (contended) | p50 545 ms, p95 1599 ms |
| Clean sequential (1 req/s) | `/health` ~494 ms, `/api/carousels` ~458 ms, `/api/products` (unfiltered) ~710–816 ms |

**Timing decomposition:** network RTT ≈ 75 ms; TLS handshake ≈ 200 ms (amortized by keep-alive); **server processing ≈ 150–220 ms** even for trivial endpoints (the `/health` DB check itself is 2 ms, so this is fixed middleware overhead). Unfiltered `/api/products` adds ~290 ms for its 347 KB payload (F-01).

**Why a 500-VU stress test can't run from here:** the 100 req/min per-IP limiter rejects everything past 100/min from one origin, so the test would measure the limiter, not server capacity. This is a *positive* DoS-resistance property. To get a real capacity curve, one of:
1. Temporarily raise/bypass the global limiter for a specific test source IP (coordinated, time-boxed), then ramp 10→500 with the brief's circuit-breaker (abort at >20 % errors or p95 cliff); **or**
2. Run against `ecom_test` on the server in a maintenance window; **or**
3. Accept read Zabbix/nginx metrics under real traffic as the performance signal.

---

## 7. Status of remaining work

The authenticated authorization tests are **complete** (owner-supplied admin + user accounts) — all passed, detailed in §4. The **only** outstanding item is:

- **Load decision** per §6: a true 10→500 VU stress test needs either the per-IP global limiter temporarily raised for a known test IP (then I run the circuit-breaker ramp), or a maintenance-window run against `ecom_test`, or acceptance of real-traffic Zabbix/nginx metrics as the performance signal. From a single IP on the live limiter, capacity testing is not possible.

---

## 8. Top 5 quick wins

1. **Page `GET /api/products`** and clamp `pageSize` (F-01) — biggest payload/latency win, scales with catalog growth.
2. **Raise password minimum** to ≥8 and set Identity `PasswordOptions` (F-02).
3. **Trim `OrderItemCreateDto`** to `ProductId` + `Quantity` (F-03) — removes price-tampering ambiguity.
4. **Suppress the `nginx` server banner** (F-04).
5. **Confirm AS-01 rotation** operationally (keys revoked/rotated, not just blanked in config) — source looks clean; verify at the deployment secret store.
