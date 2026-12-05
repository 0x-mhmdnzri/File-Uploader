# 16 — Modern Addenda and Corrections to the 2011 Text

The book's *principles* are timeless; its *specifics* date from 2011. Use this file whenever the book-derived advice and current practice differ. Always prefer the **[MODERN]** guidance.

## Contents
1. Where the book is dated → what to do now
2. Vulnerability classes that postdate or were minor in the book
3. API-specific security
4. Front-end/browser platform hardening available now
5. Supply chain and build security
6. AI/LLM-integrated features
7. Privacy and compliance hooks

## 1. Where the book is dated → what to do now
| Book-era advice | Current practice |
|---|---|
| Salted SHA-256 for password storage | Argon2id / scrypt / bcrypt (`03`) |
| Complex passwords + forced periodic changes | Length + breached-password screening; rotate only on compromise (NIST 800-63B) |
| One session per user, ~10-minute idle timeout as a general rule | Choose by risk; idle + absolute timeouts; list/revoke sessions |
| Hidden-field/URL tokens to avoid cookies when disabled | Cookies with `Secure; HttpOnly; SameSite`; never tokens in URLs |
| CSRF tokens alone | SameSite + tokens + Origin/Fetch-Metadata + custom headers |
| X-Frame-Options | CSP `frame-ancestors` (+ XFO for legacy) |
| Reject-known-bad filters as partial mitigation | Safe APIs by construction; allow-lists; CSP |
| Flash/Silverlight/Java applet/ActiveX security chapters | Obsolete — remove those technologies |
| IE-specific quirks (conditional comments, userData, expression()) | Drop IE support; ignore |
| `register_globals`, `magic_quotes`, `safe_mode` (PHP) | Removed; upgrade PHP; use hardening list in `11` |
| TLS considerations (SSLv3/TLS1.0) | TLS 1.2/1.3 only; HSTS; automated certs |
| Server-side redirection mentioned briefly | **SSRF** is a first-class class (`06` §8) |
| Web service/SOAP focus | REST/GraphQL/gRPC/WebSocket APIs (§3) |
| HTML5 local storage as emerging concern | Don't store tokens/secrets there (`07` §9) |
| Perimeter-centric hosting | Cloud/container/zero-trust: IAM, network policy, short-lived creds (`14`) |

## 2. Classes that postdate or were minor in the book
- **SSRF** and cloud metadata theft → allow-lists, resolved-IP checks, egress rules, IMDSv2.
- **Insecure deserialization** (Java, .NET, PHP, Python, Ruby, Node) → never deserialize untrusted native objects.
- **Server-side template injection** → never render user-provided templates.
- **Prototype pollution & JS supply chain** → key filtering, safe merges, lockfiles.
- **HTTP request smuggling / desync** → front-end and back-end disagree on message boundaries. Defenses: keep proxies/servers patched; reject requests with both `Content-Length` and `Transfer-Encoding` or malformed TE; normalize at the edge; prefer HTTP/2 end-to-end or disable connection reuse to back-ends that can't be verified; don't let clients smuggle hop-by-hop headers; test with your own staging.
- **Web cache poisoning/deception** → cache key hygiene; don't reflect unkeyed headers into cacheable responses; `Cache-Control: no-store` for private content; avoid path-suffix ambiguity (`/account/x.css`).
- **Host-header attacks** (reset-link poisoning) → use configured canonical base URL; allow-list hosts.
- **JWT/OAuth/OIDC/SAML pitfalls** → `04` §6, `03` §12.
- **Subdomain takeover** → remove dangling DNS; inventory.
- **Race conditions at scale (single-packet attacks)** → atomic DB ops, idempotency (`08` §7).
- **Business-logic and API abuse (BOLA/BFLA, excessive data exposure, mass assignment)** → `05`, `02`.
- **Resource exhaustion** (ReDoS, zip bombs, GraphQL depth/complexity, unbounded pagination, expensive search) → limits (`02` §6).
- **Dependency confusion / typosquatting / malicious packages / CI compromise** → §5.
- **Open S3/GCS buckets and cloud misconfigurations** → block public access, IAM review, CSPM.

## 3. API-specific security
- **REST/JSON**: strict `Content-Type` enforcement; schema validation with `additionalProperties:false`; pagination caps; field-level authorization; consistent errors; no verbose 500s; version and retire old versions.
- **GraphQL**: disable introspection/field suggestions in production unless public by design; enforce query **depth and complexity limits**, cost analysis, persisted/allow-listed queries where feasible, per-field authorization (resolvers, not just entry points), rate-limit by cost, batch/alias limits to stop brute-force amplification, no `__debug`/playground in prod.
- **WebSockets**: authenticate during the handshake; validate `Origin` (CSWSH defense); authorize each message/action; rate-limit; size limits; don't put tokens in URLs.
- **gRPC/Protobuf**: mTLS, per-method authz interceptors, message size limits, reflection off in prod.
- **Webhooks (inbound)**: verify HMAC signature + timestamp + replay protection; allow-listed IPs optional; idempotent processing. **Webhooks (outbound)**: SSRF controls.
- **API keys**: hashed at rest, scoped, rotated, never in URLs; per-key quotas.
- **OpenAPI** as a source of truth for tests/fuzzing; keep docs UI off or protected in prod.

## 4. Front-end/browser platform hardening available now
SameSite cookies; `__Host-`/`__Secure-` prefixes; Fetch Metadata (`Sec-Fetch-Site/Mode/Dest`) server-side filtering (reject cross-site non-navigational requests to sensitive endpoints); strict CSP with nonces + `strict-dynamic`; Trusted Types; COOP/COEP/CORP; `Permissions-Policy`; SRI; `Clear-Site-Data`; Origin-Agent-Cluster; sandboxed iframes; WebAuthn/passkeys; Storage Access/partitioned cookies (CHIPS) for legit embeds; `Referrer-Policy` default; HTTPS-only mode / HSTS preload.

## 5. Supply chain and build security
Lockfiles + integrity hashes; pinned base images by digest; automated updates with review; SCA gating; minimal dependencies; disable install scripts where feasible; private registry/proxy with allow-lists; namespace/scope protection against dependency confusion; verify signatures/provenance (sigstore, npm provenance, SLSA); SBOMs; protected branches & required reviews; least-privilege short-lived CI tokens; separate build and deploy permissions; no secrets on PR builds from forks; reproducible builds when possible; monitor advisories (GitHub Advisory DB, OSV).

## 6. AI/LLM-integrated features (if the product uses them)
Treat model input **and output** as untrusted: prompt injection (direct and via retrieved documents/web pages/emails) can exfiltrate data or trigger actions. Controls: least-privilege tool access; human confirmation for side-effecting actions; no secrets in prompts; output encoding like any untrusted data (XSS, markdown-image exfiltration, SQL/command generation never executed unreviewed); per-user data scoping in retrieval (authorization at retrieval time); rate/budget limits; logging with PII care; egress restrictions for agent tools; allow-listed URLs/domains.

## 7. Privacy and compliance hooks
Data inventory and minimization; encryption at rest/in transit; retention and deletion paths; DSAR export/delete flows with strong authentication; consent records; breach notification runbook; processor agreements; regional data residency; PII-safe logging. Map controls to the relevant frameworks (OWASP ASVS levels, PCI DSS, SOC 2, ISO 27001, GDPR) in the security report — use **ASVS Level 2** as the default target for apps handling sensitive data, Level 3 for high-value/critical.
