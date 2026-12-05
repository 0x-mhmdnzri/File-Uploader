# 05 — Access Control
(WAHH Ch.8 "Attacking Access Controls" → "Securing Access Controls" and the multilayered privilege model)

## Contents
1. Principles
2. Enforcement architecture
3. Object-level and function-level checks
4. Multistage processes
5. Static files and file downloads
6. HTTP methods and platform config
7. Multi-tenancy
8. Multilayer privilege model & matrix
9. Admin interfaces
10. Testing
11. Checklist

## 1. Principles
- **Deny by default.** A route/function/object with no explicit rule is inaccessible.
- **Enforce on the server, on every request**, at the point of data access — not by hiding links, buttons or menus.
- **Least privilege** for users, services, DB accounts, OS accounts, API keys.
- **Don't rely on obscurity**: unguessable URLs, hidden admin paths, opaque IDs are not access control.
- **Never trust client-supplied authority**: role/isAdmin/userId/tenantId in hidden fields, cookies, JWT claims you didn't sign/verify, query params, or `Referer`.
- Every sensitive action is also **logged**.

## 2. Enforcement architecture
- Put authorization in **one central component** (middleware/policy engine/decorator such as Casbin, OPA, CASL, Spring Security `@PreAuthorize`, Django permissions/`django-guardian`, Pundit/CanCan, ASP.NET policies). Scattered ad-hoc `if` checks are how endpoints get missed.
- Make routes **authenticated and authorized by default**; require an explicit `public` annotation to open one. Add a CI test that fails when a new route lacks an access rule.
- Authorization decisions use **server-side identity** (session) + **server-side data** (DB). Resolve resource ownership from the DB, not the request.
- Fail closed on policy-engine errors/timeouts.

## 3. Object-level and function-level checks
- **Object-level (IDOR/BOLA)**: for every ID that reaches your code (path, query, body, header), verify the caller may act on *that object*. Pattern: query scoped by owner — `WHERE id = :id AND owner_id = :session_user` — so unauthorized objects simply don't exist for the caller (return 404 or uniform 403).
- **Function-level (BFLA)**: each privileged function (admin, export, impersonate, refund, role change) checks role/permission itself, independent of UI.
- **Property-level**: restrict which fields a role can read/write (mass assignment & excessive data exposure) — explicit response DTOs; no `SELECT *`→serialize.
- Identifiers: prefer non-sequential IDs (UUID) to reduce enumeration, but **still authorize**.
- Re-check on each step of a flow and on each API call, even for "internal" or "mobile-only" endpoints.

## 4. Multistage processes
Where a function spans several requests (checkout, wizard, approval, multi-step admin action), each stage must independently verify (a) the caller's rights and (b) that required previous stages completed, using **server-side state** (state machine). Don't accept a "step=3" parameter or hidden field as proof. Test by requesting later steps directly.

## 5. Static files and file downloads
Files served directly by the web server bypass app logic. For private files: serve through an authorizing handler (or pre-signed, short-lived, single-purpose URLs from object storage), never by a guessable public path. Keep uploads and backups out of web-served directories. Re-check authorization on download endpoints taking `file=`/`id=`.

## 6. HTTP methods and platform configuration
- Platform-level rules that restrict by method + URL create gaps: a rule protecting `POST /admin` may not cover `GET`, `HEAD`, or an arbitrary verb; frameworks may accept `X-HTTP-Method-Override` or `_method`. Use **default-deny** rule sets (final rule denies everything unmatched) and restrict to the methods you actually implement. Disable method-override features unless needed.
- Ensure case/encoding/trailing-slash/path-normalization variants (`/Admin`, `/admin/`, `/admin/..;/`, `%2e`, double slashes) hit the same rule as the canonical path — rely on the framework's router + authz middleware, not regexes on raw paths at a proxy.
- Don't depend on `Referer` or `Origin` for authorization.

## 7. Multi-tenancy
- Every tenant-owned table has `tenant_id`; every query is tenant-scoped via a **mandatory** layer (ORM default scope, repository base class, or DB **row-level security**). Don't rely on developers remembering to add the filter.
- Postgres RLS example in `14`. Test cross-tenant access for every endpoint.
- Separate caches, queues, search indexes, file prefixes and encryption keys per tenant where sensitivity warrants.

## 8. Multilayer privilege model & matrix
Authorization should exist at **several tiers** so one miss isn't fatal:
- **Application server / framework**: role-based URL-prefix rules (default-deny).
- **Application code**: object/function/property checks (programmatic control).
- **Database**: different DB accounts for different functions (read-only account for reporting/read paths; no DDL for the runtime account); fine-grained table/column grants; RLS.
- **OS**: each component runs as its own least-privileged user; filesystem permissions minimal.
- **Network**: DB and internal services unreachable from the internet and from unrelated services.
Design with a **privilege matrix** (`assets/templates/PRIVILEGE_MATRIX.md`): rows = functions/resources, columns = roles, cells = allowed actions at each tier. Use it as the source for tests.
Access-control styles to combine consciously: **RBAC** (named roles → quick up-front rejection), **ABAC/programmatic** (fine-grained rules using attributes/ownership), **DAC** (owners delegate on resources they own; default closed), and **declarative** DB/platform restrictions. Keep roles few enough to manage, many enough not to over-grant.

## 9. Admin interfaces
Separate host/path with network restriction (VPN/IP allow-list/zero-trust proxy), mandatory MFA, short sessions, full audit logging, no shared accounts, break-glass procedure. Admin features (user management, impersonation, data export, config, debug, DB consoles) must never be reachable from the public listener unauthenticated. Remove framework admin consoles/actuators from production or lock them (`10`).

## 10. Testing
Automate a matrix: for each role (anonymous, user A, user B, admin) × each route/method × own vs. foreign object → assert expected status. Include: direct access to later workflow steps; changing IDs in every parameter; alternate HTTP methods; static file URLs; API vs. UI paths; tenant boundary. Run in CI.

## 11. Checklist
- [ ] Central, default-deny authorization; routes can't ship without a rule (CI test)
- [ ] Object-level checks via owner-scoped queries; function- and property-level checks
- [ ] No client-supplied role/owner/tenant trusted
- [ ] Multistage flows enforced server-side
- [ ] Private files served via authorized handler or short-lived signed URLs
- [ ] Method/path normalization consistent; method override off
- [ ] Tenant isolation enforced below app code (RLS/scoped repos) and tested
- [ ] DB accounts, OS users, network paths least-privileged; privilege matrix documented
- [ ] Admin interfaces isolated, MFA, audited
- [ ] Automated role × route × object tests in CI
