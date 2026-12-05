# 15 — Verification and Testing (prove the controls work)
(WAHH Ch.20 toolkit & Ch.21 methodology, inverted: the book's attack checklist becomes your **self-audit checklist** for systems you own)

## Contents
1. Principle
2. Automated tests to write
3. Scanner stack
4. Manual self-audit checklist (by area)
5. CI gates
6. Release / "definition of done" checklist
7. Evidence and reporting

## 1. Principle
A control is real only if a test fails when it is removed. Every invariant in `SKILL.md` should map to (a) an automated test, (b) a CI gate, or (c) a documented manual check with an owner. Only test systems you own/are authorized to test, in staging with synthetic data.

## 2. Automated tests to write (adapt to the stack)
**Route/authorization inventory**
- Enumerate all routes from the framework (router dump). Assert: each route is either explicitly `public` or requires auth; admin routes require admin.
- Role matrix test: for roles {anonymous, userA, userB, admin} × routes × methods → expected status. Include object-level tests: userA requesting userB's object IDs (all ID-bearing params) → 403/404; tenant A → tenant B.
- Multistage flows: calling step N+1 directly without step N → rejected.
**Authentication/session**
- Login failures: identical status/body for unknown user vs wrong password; timing within tolerance (statistical test).
- Lockout/rate limit triggers after N attempts (account and IP); reset token single-use and expires; reset invalidates sessions.
- Session ID changes after login; old ID rejected; logout invalidates server-side; idle/absolute timeouts; cookie flags (`Secure`, `HttpOnly`, `SameSite`, `__Host-`).
- Password storage: when local passwords are approved, stored values use the approved salted hash format and configured work factor. Logs and DB contain no plaintext passwords.
**Input controls (fixed contract tests with synthetic data)**
- Assert query parameters are bound as data, across both the current request and stored values reused later.
- Assert HTML metacharacters are encoded in the relevant context when the service renders a page.
- Test file containment and size/type validation using disposable fixtures. Test XML parser policy with non-referencing documents.
- Test outbound destination rules using an in-process mock resolver and transport, with no requests to real blocked destinations.
**Client-side**
- CSRF: state-changing request without/with wrong token or with foreign `Origin` → rejected; GET with side effects absent.
- Headers: verify the required policy for the affected response type. CSP and framing controls apply to rendered documents. Check that error responses avoid internal details.
- CORS: for HamKara same-origin, an external Origin receives no allow-origin header. If a cross-origin policy is later approved, verify listed and unlisted origins on the affected routes.
- Redirects: external/`//host`/encoded variants rejected.
**Logic/concurrency**
- Negative/zero/huge/decimal quantities; promo reuse; repeated submissions; parallel requests (N threads) against balance/coupon/inventory endpoints → invariants hold.
**Errors/disclosure**
- Verify relevant status codes through known local routes and assert contract-compliant bodies without stack traces, paths or SQL. Compare the deployed artifact inventory with the routes and assets intended for production.
**Operational**
- Logs contain auth/authorization/validation events with context and **no** secrets (grep test fixtures through the log pipeline).

## 3. Scanner stack (run against your own code/staging)
| Layer | Tools (pick per stack) | Purpose |
|---|---|---|
| Secrets | gitleaks, trufflehog | Committed credentials |
| SAST | Semgrep (`p/owasp-top-ten`, language packs), CodeQL, Bandit (Py), gosec (Go), Brakeman (Rails), SpotBugs+FindSecBugs (Java), eslint-plugin-security, PHPStan/Psalm, SonarQube | Dangerous sinks, taint |
| SCA | npm audit / pip-audit / OSV-Scanner / OWASP Dependency-Check / govulncheck / bundler-audit / Dependabot / Renovate | Known-vulnerable dependencies |
| IaC/container | Trivy, Grype, Checkov, kube-linter, hadolint, Dockle | Misconfig & image CVEs |
| TLS/headers | Ingress config review and offline header review with `scripts/audit_headers.py` | Transport and header posture |
| Parser checks | Fixed synthetic boundary tests in the local test process | Robust parsing and bounded workloads |
| Dependency confusion/supply chain | `npm audit signatures`, cosign/sigstore verify, SBOM diff | Integrity |
Scanner results are **leads**; a clean scan ≠ secure (scanners miss logic and access-control flaws — only your role/object tests and review catch those).

## 4. Manual self-audit checklist (the book's methodology, as questions)
**Mapping (know your surface)**: Do you have a complete route/parameter/header inventory? Hidden/legacy/debug endpoints? Alternate API versions? Admin paths? Are old subdomains/hosts decommissioned? Does the source, route and artifact inventory include assets outside the published contract?
**Client-side controls**: Which rules exist only in the browser? Are they re-enforced server-side? Is any decision data (price, role, step) round-tripped via hidden fields/cookies/params?
**Authentication**: weak password acceptance; username enumeration (login, reset, signup); brute-force limits; reset/recovery token strength; remember-me; multistage flaws; fail-open paths; credential transport and storage.
**Session**: token randomness/length; cookie flags and scope; fixation; logout; timeouts; token in URL/logs; CSRF protections.
**Access control**: horizontal (other users' objects), vertical (admin functions), multistage, static files, method override, tenant isolation.
**Injection**: every parameter into SQL/NoSQL/LDAP/XPath/OS/path/XML/SMTP/template/SSRF sinks (see `06`).
**Client-side attacks**: reflected/stored/DOM XSS in every context; CSRF; clickjacking; redirects; CORS; postMessage.
**Logic**: out-of-order, repeated, parallel, negative/extreme, missing/extra parameters, role switching.
**Information disclosure**: errors, banners, comments, maps, backups, docs, enumeration, metadata.
**Architecture/server**: default content/creds, dangerous methods, directory listing, admin consoles, exposed backends, tier segregation, patch level.
**Native code**: any C/C++ components and their hardening/fuzzing status.
**Source review**: run `scripts/scan_sinks.py` + manual taint tracing (`11`).
**Operations**: logging, alerting, incident drill, backup restore test, secret rotation.

## 5. CI gates (block merge/deploy when…)
- New secrets detected; high/critical SAST/SCA/container findings without a time-boxed exception
- Route without authorization annotation; role-matrix or object-level test fails
- Security header/CSP/cookie assertions fail on staging smoke test
- Dockerfile/K8s lint violations (root user, `latest`, privileged, no limits)
- Migration or config change touching auth, authz, crypto, or security headers lacks security-owner review
- Dependency lockfile missing or unpinned base images

## 6. Release / definition of done
- [ ] Threat model updated for new features; privilege matrix current
- [ ] All invariants in `SKILL.md` verified (link to test or evidence)
- [ ] Local contract checks and recorded header/TLS verification complete or evidence gaps documented
- [ ] Dependencies/images patched; SBOM stored
- [ ] Secrets rotated if exposed; none in repo/images/bundles
- [ ] Logging/alerting verified with a test event; incident runbook current; backup restore tested within the last quarter
- [ ] Rollback plan; feature flags for risky security changes (CSP, HSTS, SameSite)

## 7. Evidence and reporting
Record for each control: *what it protects, where implemented (file/line/config), how verified (test name/command/output), residual risk, owner*. Use `assets/templates/SECURITY_REPORT.md`. Never claim "secure" — claim "no known vulnerabilities of classes X, Y, Z were found by tests A, B, C on date D, with the following residual risks".
