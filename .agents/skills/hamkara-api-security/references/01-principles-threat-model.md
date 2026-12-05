# 01 — Principles and Threat Modeling
(WAHH Ch.1 "Web Application (In)security", Ch.2 "Core Defense Mechanisms", Ch.4 attack-surface mapping, Ch.21 methodology — used here defensively)

## Contents
1. The core problem
2. The four defense mechanisms every app needs
3. Why apps stay insecure (and what that implies for you)
4. Entry-point inventory
5. Trust boundaries
6. Threat-model procedure
7. Prioritization
8. Defense-in-depth layering

## 1. The core problem
Users (and attackers) can send **arbitrary input** — any value in any field, header, cookie, or file, in any order, at any rate, from any client. Code running in the browser can be bypassed entirely by talking to the server directly. So:
- Anything the client sends is *data to be verified*, never *a decision already made*.
- The server must independently re-derive every security decision: who is this, what may they do, is this value acceptable, is this step allowed now.

## 2. The four mechanisms (the whole app's security rests on these)
| Mechanism | Job | Typical failure |
|---|---|---|
| Handling user access | Authentication, session management, access control — a chain only as strong as its weakest link | One weak link (e.g., predictable reset token) bypasses the rest |
| Handling user input | Validate/encode/neutralize everything entering or crossing a boundary | Blacklists, validate-before-decode, client-only checks |
| Handling attackers | Safe errors, audit logs, alerting, automated reaction | Verbose errors, no logs, no one watching |
| Managing the application | Admin interfaces, config, deployment | Admin panel reachable by anyone, defaults left on |

Admin/management functions are themselves part of the attack surface and are frequently the weakest part: lock them down harder than user-facing code (see `05`, `10`).

## 3. Why apps stay insecure → implications
- *Security awareness is immature* → don't assume the next developer knows; encode safety in frameworks, linters, CI.
- *Home-grown components* → prefer vetted libraries over custom auth/crypto/sanitizers.
- *Deceptive simplicity* → a 20-line feature can hide an injection; review everything that touches input.
- *Rapid development / resource constraints* → automate checks; make the secure way the easy way.
- *Overextended technologies* → every added feature (uploads, XML, webhooks, rich text, plugins) multiplies surface; remove what isn't needed.

## 4. Entry-point inventory (do this explicitly)
List every place data enters. Missing one is how breaches happen.
- URL path segments, query string, form fields, JSON/XML bodies, multipart parts
- HTTP headers: `Cookie`, `Referer`, `Origin`, `User-Agent`, `X-Forwarded-For/Host/Proto`, `Host`, `Accept-*`, custom headers
- File uploads (name, content-type, content, metadata)
- WebSockets / SSE messages, GraphQL variables
- Webhooks and callbacks from third parties
- Data read from DB, cache, queues, files (second-order input)
- Inbound email, imported CSV/XML/Excel, URLs fetched server-side
- Environment/config values editable by lower-trust actors
- Client-held state: hidden fields, tokens, local storage, JWT claims

## 5. Trust boundaries
Mark every line where data crosses between different trust levels: browser→edge, edge→app, app→DB, app→third-party API, app→OS (shell/filesystem), service→service, admin→prod. **Validate, authenticate and encode at each crossing**, not only the first. Never let a downstream component assume "upstream already checked".

## 6. Threat-model procedure
1. **Assets**: what is worth stealing/altering/denying (credentials, PII, payment data, admin capability, availability, integrity of business records, source code, signing keys).
2. **Actors**: anonymous, authenticated user, other tenant, malicious insider, compromised third party, automated bot, admin with a stolen session.
3. **Entry points & flows**: from §4; sketch data flow.
4. **Per entry point ask six questions**: Can it be forged? Tampered with? Replayed? Disclose more than intended? Be abused at volume? Used to escalate privilege?
5. **Map to controls** from the reference files; record gaps.
6. **Write assumptions explicitly** (e.g., "all admin traffic arrives via VPN"). Assumptions are where logic flaws hide; each must be enforced, not hoped.
Use `assets/templates/THREAT_MODEL.md`.

## 7. Prioritization
Fix in this order unless the project's context says otherwise:
1. Authentication/session/access-control gaps (they nullify every other control)
2. Injection into interpreters (SQL, OS, template, XML, path, SSRF)
3. Exposure of secrets/credentials and admin interfaces
4. XSS/CSRF and client-side attacks
5. Logic flaws in money/identity/state flows
6. Information disclosure, general hardening, headers
7. Availability controls (limits, timeouts)

## 8. Defense-in-depth layering
Each layer should be able to stop an attack that slips past the one above:
```
Edge/CDN/WAF (coarse filtering, rate limits, TLS)      <- supplements, never replaces app fixes
Reverse proxy (size/time limits, header normalization)
Application framework (CSRF, auto-escape, authz middleware)
Application code (validation, business rules, parameterization)
Runtime (non-root, read-only FS, seccomp, resource limits)
Database (least-privilege accounts, RLS, no dangerous features)
Network (segmentation, egress allow-list, private subnets)
Monitoring (logs, alerts, anomaly detection, incident runbook)
```
A WAF or filter is a speed bump; the real fix is always in the code/config that creates the vulnerability.
