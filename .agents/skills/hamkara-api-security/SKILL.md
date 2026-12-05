---
name: hamkara-api-security
description: "Harden the changed HamKara ASP.NET Core Web API service after the requested task passes its functional checks. Use for scoped security review, input and access controls, EF Core and PostgreSQL, HTTPS and proxy configuration, logs and secrets, and defensive verification."
---

# Web Fortress — build the hardest-to-breach web service you can

This skill turns the attacker's-eye knowledge of *The Web Application Hacker's Handbook* (WAHH) into **defensive engineering**. The book teaches how real applications get broken; this skill uses that knowledge to decide, for a specific project, exactly which controls to build, which configuration values to set, and how to prove they work.

Respond in the language the user writes in (e.g. Persian/Farsi), but keep code, config, header names and identifiers in their original form.

## Stance (why the rules below exist)

WAHH's central insight: **the user controls every byte of every request** — parameters, cookies, headers, hidden fields, file names, and the order and timing of requests. Nothing that runs in the user's browser is a control; it is a suggestion. Every serious vulnerability is some form of the application *trusting something it should have verified*, or *mixing data with instructions* in an interpreter (SQL, HTML, shell, XML, paths, headers). So the strongest posture is:

1. Make unsafe states **structurally impossible** (parameterized queries, auto-escaping templates, default-deny authorization) rather than "filtered".
2. Layer defenses so one failure is not a breach (app → framework → web server → network → OS → database).
3. Make attacks **noisy** (logging, alerting) and **expensive** (rate limits, quotas, timeouts).
4. **Verify** — a control that was never tested is a hope, not a control.

"Impenetrable" does not exist; say so honestly in reports. The achievable goal is: no known-class vulnerabilities, minimal blast radius, fast detection, and tested recovery.

## HamKara development order

[Project rules](../../../AGENTS.md), [development workflow](../../../agent.md), [product decisions](../../../memory.md), and the [security baseline](../../../docs/security/SECURITY.md) take precedence over generic examples in this bundle. Read only the affected project's AGENT.md before editing it.

For an implementation task, deliver the requested behavior first and confirm it through its normal entry point. Authorization, validation, and data integrity required for that behavior belong in the implementation. Then harden the changed service and its directly affected HTTP, data, or deployment boundary using the phases below. Repeat the functional check after hardening. A security-only audit starts at Phase 0 and reports findings or makes the hardening changes already authorized by the task.

Keep the pass focused on the changed service. Finish independent in-scope fixes and log any broader work in the report. Follow repository approval rules for entity and static model edits, migrations, NuGet packages, and transactions that span business services.

## Operating procedure

**Phase 0 — Inspect the changed boundary.** Trace the controller, DTO, service, EF Core query or command, and response. Include middleware, the PostgreSQL role, logs, or outbound requests when they are affected. Use the current source and effective settings. If source review needs a quick second pass, run the read-only `scripts/scan_sinks.py` on the changed source files. Treat output as leads.

**Phase 1 — Threat model.** Identify the actor, operation, target, affected data, assets and trust boundary. For authorization use the product decisions in memory and the local role matrix template. For new or changed calendar writes check ownership, current coordinator coverage, every added/edited/implicitly removed interval, and whole-day preservation on rejection. Leave policy decisions remain open.

**Phase 2 — Platform controls.** Apply only settings needed by the changed service with the [ASP.NET Core profile](references/13-config-frameworks.md#5-net--aspnet-core-10--hamkara) and the security control IDs. Use the actual ingress, hosts, probe, auth mode and deployment topology. Mark missing environment facts as unverified.

**Phase 3 — Code controls.** Use the matching references below for typed DTO validation, function/object/property authorization, query scoping, parameterized SQL, cancellation and bounded workloads, and safe errors and logs. Keep controllers thin and business rules in the service.

**Phase 4 — Secure code review.** Trace untrusted inputs to each affected sink using `references/11-secure-code-review.md`. Repair the responsible layer with the smallest change that preserves the functional checks.

**Phase 5 — Verify.** Exercise the ordinary application entry point and a focused denial or boundary test with synthetic data. Verify unchanged data after rejection, where relevant. Review deployment settings and known-route response headers locally. `scripts/audit_headers.py` analyzes a saved header file offline. Record checks that depend on a real deployment as unverified.

**Phase 6 — Report.** Record the functional result, hardening changes, security control IDs, tested evidence, and remaining decisions. Use `assets/templates/SECURITY_REPORT.md` for larger reviews.

## Non-negotiable invariants

Apply the controls that match the changed service and its actual transport, identity, and data boundaries. Project rules govern implementation. Each reference gives more detail.

- All input is hostile, including headers, cookies, file names, data read back from your own DB (second-order), and third-party API responses. → `02`
- Server-side validation always; allow-list ("known good") over block-list; validate after canonicalization. → `02`
- Parameterized queries / argument arrays / safe APIs for every interpreter; never string-build commands, queries, paths, XML, LDAP, or headers from input. → `06`
- Context-aware output encoding via an auto-escaping template engine; strict CSP for rendered pages as the second layer. → `07`
- Authorization checked server-side on **every** request, default-deny, centralized, object-level (ownership derived from the session, never from a request parameter). → `05`
- If local passwords are approved, use a vetted salted password hasher and documented work factor; enable MFA where required; generic failure messages; rate limiting; no secrets in URLs or logs. → `03`
- If server sessions are used, session IDs are opaque CSPRNG values (≥128-bit), cookies `Secure; HttpOnly; SameSite`, rotated at login/privilege change, destroyed on logout, with idle and absolute timeouts. → `04`
- Apply CSRF protection when clients send ambient credentials. Restrict framing for rendered pages. HamKara uses same-origin and has no CORS policy. → `07`
- TLS 1.2+/1.3 only, HSTS, no mixed content. → `12`
- Errors are generic to users and detailed only in protected logs; no stack traces, banners, debug modes, source maps, backup files or default content in production. → `09`
- Least privilege at every tier: separate DB accounts per function, non-root unprivileged processes, minimal network exposure, secrets outside the repo. → `10`, `14`
- Security-relevant events are logged, protected, and alerted on. → `09`
- Every business flow has been reviewed for out-of-order, repeated, parallel, negative and extreme-value abuse. → `08`
- Dependencies pinned, scanned, and updated; the runtime and web server patched. → `10`, `16`

## Reference router

Read only what the task needs.

| File | Read when |
|---|---|
| `references/01-principles-threat-model.md` | Starting any engagement; threat modeling; deciding priorities |
| `references/02-input-handling.md` | Validation, canonicalization, encoding, uploads, mass assignment |
| `references/03-authentication.md` | Login, registration, password change/reset, MFA, remember-me, OAuth/OIDC |
| `references/04-session-management.md` | Cookies, tokens, JWT, timeouts, logout, fixation |
| `references/05-access-control.md` | Roles, IDOR/BOLA, multi-tenancy, admin areas, privilege matrix |
| `references/06-injection-and-backend.md` | SQL/NoSQL/LDAP/XPath/OS/path/XML/SSRF/SMTP/header/deserialization/template injection |
| `references/07-client-side-attacks.md` | XSS, CSRF, clickjacking, CORS, redirects, CSP, local storage |
| `references/08-client-controls-and-logic-flaws.md` | Trusting client data, business-logic abuse, race conditions |
| `references/09-errors-logging-disclosure.md` | Error handling, audit logs, alerting, information leakage |
| `references/10-architecture-server-native.md` | Tiering, segregation, shared hosting, web/app server, native code, supply chain |
| `references/11-secure-code-review.md` | Reviewing code; dangerous APIs per language; PHP/Java/.NET/Python/Node/Ruby/Go |
| `references/12-config-web-and-tls.md` | Security headers, CSP, nginx, Apache, TLS, CORS, rate limits |
| `references/13-config-frameworks.md` | HamKara ASP.NET Core profile in §5; other stacks are reference material |
| `references/14-config-infra-db-containers.md` | Postgres/MySQL roles & RLS, Docker, Compose, Kubernetes, CI/CD, secrets |
| `references/15-verification-and-testing.md` | Proving controls work; local tests, source checks, CI gates, release checklist |
| `references/16-modern-addenda.md` | Things newer than the 2011 book (SSRF, JWT, GraphQL, smuggling, supply chain…) and where the book's advice is dated |

## Rules for producing configuration

1. **Detect, then specify.** Use the project's actual framework, versions and file layout. If a value depends on facts you lack (domain names, CDN, third-party scripts), state the assumption and mark the placeholder clearly.
2. **Verify volatile facts.** Library APIs, option names, TLS cipher recommendations and framework defaults change. When a web search tool is available, check the current official docs for any option you are not certain about, and note the version you targeted. Mozilla's SSL Configuration Generator and the framework's own security docs are the authority for TLS and framework flags.
3. **Explain each hardening line** in a short comment (what it blocks). Unexplained config gets deleted by the next maintainer.
4. **Do not break the app silently.** CSP, `SameSite=Strict`, COOP/COEP, HSTS preload and strict CORS can break legitimate behavior. Introduce them with the safe rollout path (Report-Only first for CSP; short HSTS max-age first) and say so.
5. **Prefer removal to protection.** Delete unused endpoints, default pages, debug routes, sample apps, admin consoles, and unused HTTP methods rather than guarding them.
6. **Fail closed.** Any exception in an auth/authorization path must deny and invalidate state.
7. **Never invent security.** No home-grown crypto, custom token schemes, or "encryption" of passwords. Use vetted libraries and platform primitives.

## Handling dated advice from the book

The book was published in 2011. Its *principles* are durable; some *specifics* are not (e.g., it discusses salted SHA-256 for passwords, ActiveX/Flash/Silverlight, Internet Explorer behaviors, and predates SameSite cookies, CSP maturity, SSRF as a named class, JWT, containers, and modern supply-chain attacks). Where a reference file says **[MODERN]**, follow it over the book's literal text; `references/16-modern-addenda.md` has the full list.

## Defensive scope

Use source review, configuration review, synthetic data, fixed contract tests, and local evidence. Keep testing focused on whether the intended control accepts or rejects defined inputs. Exclude exploit development, vulnerability reproduction, automated offensive workflows, and undisclosed credentials from the work.
