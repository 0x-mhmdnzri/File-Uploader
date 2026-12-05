# 10 — Architecture, Servers, Native Code, Supply Chain
(WAHH Ch.16 "Attacking Native Compiled Applications", Ch.17 "Attacking Application Architecture", Ch.18 "Attacking the Application Server")

## Contents
1. Tiered architecture
2. Segregation of components
3. Shared hosting / multi-tenant platforms
4. Web server hardening
5. Application server hardening
6. Reverse proxy / WAF role
7. Native code (memory safety)
8. Patching and supply chain
9. Network and cloud
10. Checklist

## 1. Tiered architecture
Typical tiers: edge/proxy → web → application → data → back-end/mainframe/third parties. Each tier is a separate trust zone:
- **Each tier assumes the others may be compromised.** Do not let the app tier run as DB admin; do not let the web tier have shell access to the app tier; don't trust headers (`X-Forwarded-*`, `X-User`) unless set by your own proxy and stripped from client input.
- **Least privilege per tier**: dedicated OS user, dedicated DB credentials, dedicated IAM role, minimal filesystem access, minimal outbound network.
- **Authenticate service-to-service** (mTLS, signed tokens), don't rely on "it's on the internal network".
- A compromise of one tier must not yield **all** secrets: keep keys in a KMS, not in the app server's config; separate credentials per service; scope each to the single resource it needs.
- Validate input again at each tier (see `01` §5).
- Don't expose back-end admin interfaces (DB consoles, message brokers, caches such as Redis/Memcached/Elasticsearch/MongoDB, JMX, Docker/K8s APIs) to the internet — bind to private interfaces, require auth, TLS.

## 2. Segregation of components
- Put different applications and functions on **separate hosts/containers/accounts/networks** so a flaw in a low-value component can't reach a high-value one (e.g., marketing site vs. payments; admin vs. public; file-processing workers vs. API).
- Network segmentation with default-deny between segments; allow only required ports/flows. Egress filtering for app tiers (blocks SSRF pivoting and C2).
- Separate environments (dev/stage/prod) with separate credentials/data; never use production data in dev.
- Isolate risky processing (image/PDF/office conversion, headless browsers, user-supplied code) in sandboxes with no network and no secrets.

## 3. Shared hosting / multi-tenant platforms
Where several customers or apps share infrastructure, the threat is **cross-tenant** access via shared filesystem, shared database, shared process, or shared admin tooling.
- Strong isolation primitives: separate containers/VMs per tenant or at least per-tenant OS user, chroot/jail, read-only mounts, per-tenant DB and credentials, per-tenant keys.
- Shared application services must enforce tenant scoping in code *and* in the data layer (`05` §7), and avoid shared mutable global state, shared caches without tenant keys, and shared upload directories.
- No tenant-controlled code should run in the same process as another tenant's; if platform extensibility exists, sandbox it.
- Limit resource usage per tenant (CPU/mem/IO/rate) to contain noisy-neighbor and DoS.
- Customer-facing management consoles are high-value: harden as admin interfaces.

## 4. Web server hardening
Typical weaknesses (book Ch.18) and fixes:
- **Default credentials and default content**: remove sample apps, manuals, example scripts, default admin consoles/accounts; change all default passwords; delete unused modules.
- **Dangerous HTTP methods**: allow only `GET/HEAD/POST` (+ `PUT/PATCH/DELETE/OPTIONS` if the API needs them); disable `TRACE`/`TRACK`, `CONNECT`, WebDAV unless needed.
- **Directory listing off**; **no server-status/info pages** public.
- **Proxy misconfiguration**: ensure the server isn't an open forward proxy; reverse-proxy rules don't allow reaching internal hosts via crafted paths (`/..;/`, encoded slashes, `@`, backslash); normalize paths consistently.
- **Virtual host / `Host` header handling**: fixed `server_name`s, a catch-all default server that returns 444/404 for unknown hosts; don't use `Host` for building security-sensitive URLs (password reset links) — use a configured canonical base URL.
- **Banners off**, error pages custom.
- **Request limits/timeouts** to blunt slow-client and oversize attacks (`12`).
- **File permissions**: web server user can read content but not write it; writable dirs (uploads/tmp) are non-executable and outside the doc root.
- **Run unprivileged**; bind low ports via capabilities or a proxy.
- **TLS** per `12`; redirect HTTP→HTTPS.
- **Logging** enabled and shipped (`09`).
- Keep an inventory of web-server modules; remove those not needed (CGI, status, autoindex, userdir, info).

## 5. Application server hardening
- Disable/lock management consoles & endpoints (Tomcat Manager, JBoss/WildFly consoles, WebLogic/WebSphere admin, Spring Boot actuator, Django admin, Flask debug, Node inspector `--inspect`, PHP-FPM status, JMX). If needed, bind to localhost/private network with strong authentication and MFA/VPN.
- Remove default apps/sample servlets/examples; set strong admin credentials; unique per environment.
- Disable directory traversal-prone features; keep server and libraries patched (several historical app-server flaws are path-normalization issues).
- Run with a dedicated low-privilege user and a security manager/sandbox where available; restrict JVM/Node/PHP file-system and network permissions (`open_basedir`, containers).
- Limit thread pools, request sizes, upload sizes, and execution time.
- Configure session cookie attributes at the container level too (`04`).
- Production profiles: debug off, dev tools off, hot-reload off, verbose logging off.

## 6. Reverse proxy / WAF role
A WAF/CDN/API gateway is useful for virtual patching, coarse rate limiting, bot management, TLS offload, and DDoS absorption — but filters are bypassable by design (`02` §1). Use as **additional layer**; keep rulesets updated (e.g., OWASP Core Rule Set in detection → blocking), and never defer a code fix because "the WAF blocks it". Ensure the origin only accepts traffic from the proxy (firewall/allow-list/mTLS) so the WAF can't be bypassed by hitting the origin IP.

## 7. Native code (memory safety)  (Ch.16)
Buffer overflows, integer errors and format-string bugs in C/C++ components (CGI binaries, modules, image libs, native extensions) can yield remote code execution.
- **Prefer memory-safe languages** (Rust, Go, Java, C#, Python, JS) for new network-facing code; isolate unavoidable native parsers (sandbox, separate process, seccomp, no secrets).
- When native code is required: bounds-check every length; use safe string/buffer APIs (no `gets`, `strcpy`, `sprintf`, `strcat` w/o bounds); validate integer arithmetic for overflow before allocation; never pass user data as a printf format string.
- Compile with hardening: `-fstack-protector-strong -D_FORTIFY_SOURCE=2 -fPIE -pie -Wl,-z,relro,-z,now -fno-plt`, `-Wformat -Wformat-security -Werror=format-security`, enable ASLR/NX platform-wide, consider CFI/shadow stack; in CI run ASan/UBSan, fuzzing (libFuzzer/AFL++), static analysis.
- Keep native dependencies (image/XML/compression/crypto libs) patched; track CVEs with SCA tooling.
- Run native components as unprivileged users with seccomp/AppArmor/SELinux profiles and no outbound network unless required.

## 8. Patching and supply chain
- **Patch cadence**: OS, web/app server, language runtime, frameworks, and libraries; subscribe to vendor advisories; define SLAs (critical: days).
- **Dependencies**: lockfiles committed; pin versions/digests; automated updates (Dependabot/Renovate) with CI; SCA scanning (`npm audit`, `pip-audit`, OWASP Dependency-Check, Trivy, Grype, `govulncheck`, `bundler-audit`); remove unused packages; prefer well-maintained libs; verify integrity/provenance (npm provenance, sigstore/cosign, SLSA), beware typosquatting and install scripts (`--ignore-scripts` where feasible).
- **Build pipeline**: protected branches, code review, signed commits/releases, least-privilege CI tokens, no secrets in logs, ephemeral runners, SBOM generation, reproducible builds when possible.
- **Containers**: minimal base images (distroless/alpine), pinned digests, rebuild regularly, scan images.
- **Defense-in-depth for server software**: hardening + patching + monitoring + least privilege together (the book's recommendation for server software).

## 9. Network and cloud
- Default-deny security groups/firewalls; only 80/443 public (or only the CDN); admin ports (SSH/RDP/DB) on VPN/bastion or via SSM-style brokered access with MFA.
- Disable password SSH; keys/certs + MFA; no shared accounts.
- Cloud IAM: least privilege roles, no wildcard policies, no long-lived keys on servers, instance metadata v2 enforced; private buckets by default with explicit block-public-access; encryption at rest with managed keys; audit logs (CloudTrail etc.) on and alerted.
- DNS hygiene: remove dangling records (subdomain takeover), enable CAA, DNSSEC where feasible, registrar lock + MFA; email auth (SPF, DKIM, DMARC enforce).
- DDoS/availability: CDN/anycast, autoscaling limits, rate limiting, circuit breakers, bounded queues, graceful degradation.
- Backups: 3-2-1, encrypted, access-controlled, **restore-tested**, at least one immutable/offline.

## 10. Checklist
- [ ] Tiers least-privileged and mutually distrustful; no admin ports/DBs/caches exposed publicly
- [ ] Components/tenants segregated; egress filtered; sandboxes for risky processing
- [ ] Web/app server: defaults removed, methods restricted, no listings/status pages, unprivileged user, banners off
- [ ] Management consoles/actuators locked or removed
- [ ] WAF treated as supplement; origin not directly reachable
- [ ] Native code avoided or hardened, fuzzed, sandboxed
- [ ] Patching SLA; lockfiles; SCA + secret scanning + image scanning in CI; SBOM
- [ ] Cloud IAM/network/DNS/backups reviewed
