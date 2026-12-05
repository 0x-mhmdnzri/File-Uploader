# 09 — Errors, Logging, Alerting, Information Disclosure
(WAHH Ch.2 "Handling Attackers", Ch.15 "Exploiting Information Disclosure" → "Preventing Information Leakage")

## Contents
1. Error handling
2. Audit logging
3. Protecting logs
4. Alerting
5. Reacting to attacks
6. Information leakage inventory
7. Hardening steps by leak type
8. Secrets hygiene
9. Incident readiness
10. Checklist

## 1. Error handling
- Users see **generic** errors with a short **correlation ID**; details (exception, stack trace, SQL, file path, upstream response) go only to protected logs keyed by that ID.
- Catch-all handlers at the top of every request pipeline and around security-sensitive code (auth, authorization, crypto, parsing). In those paths, the handler **denies** and tears down state; it never "continues anyway".
- Uniform error responses for security-relevant branches (no differences revealing user existence, which check failed, or internal structure). Consistent status codes, body shape, and timing.
- 404 vs 403: for resources the user must not know exist, return the same response.
- Turn off debug modes/dev error pages (`DEBUG=False`, `NODE_ENV=production`, `APP_DEBUG=false`, `display_errors=Off`, Spring actuator/devtools off, `customErrors mode="RemoteOnly"/On` in ASP.NET).
- Custom error pages for 4xx/5xx at the web server so default server pages (with version banners) never appear.

## 2. Audit logging
Log events that matter for detection and forensics, each with: UTC timestamp, request/correlation ID, authenticated user ID (if any), source IP (real client via trusted proxy chain), user agent, action, target object, outcome.
Must-log events:
- Authentication: success, failure, lockout, MFA events, password change/reset, new device
- Session: creation, rotation, termination, invalid-token use
- Authorization: every denial; privilege changes; admin and impersonation actions
- Input validation failures, **especially fields the UI would have constrained** (tamper signal)
- High-value business transactions (payments, exports, bulk operations, data deletes)
- Config changes, deploys, secret/key rotation, security-control toggles
- Application errors (5xx), WAF/rate-limit triggers, unusual request volume/size
Make logs structured (JSON) for machine parsing.

## 3. Protecting logs
- **Never log**: passwords, session/API tokens, reset tokens, full card numbers/CVV, secrets, private keys, raw personal data beyond need. Mask/redact in the logging layer.
- **Log injection**: neutralize CR/LF and control characters in user-controlled values (or use structured logging that escapes), so attackers can't forge entries.
- Ship logs off-host promptly to a write-restricted, append-only store (SIEM/log service) so a compromised app server can't rewrite history; restrict read access; set retention and integrity (hash chaining/object lock) as the risk warrants.
- Sync clocks (NTP) across systems.
- Logs viewed in HTML admin pages must be output-encoded (stored XSS via log viewer is a classic).

## 4. Alerting
Logging without watching is a diary. Define alerts for:
- Bursts of failed logins/MFA/reset requests; credential-stuffing patterns across accounts
- Spikes in invalid session tokens, 4xx/5xx, validation failures, authorization denials
- Tamper signals (UI-blocked values), suspicious payload characteristics in unusual places
- Impossible travel / new geo/ASN for privileged users; use of break-glass accounts
- Abnormal request rates/sizes, scanning behavior (many 404s, sequential IDs)
- Business anomalies (refund spikes, mass exports)
Route to on-call with severity and a runbook link. Tune to avoid alert fatigue.

## 5. Reacting to attacks
Automated, proportionate, reversible: temporary IP/account throttling, challenge/CAPTCHA, step-up auth, session termination, feature kill-switches, blocking via WAF/edge. Beware **self-DoS** (lockouts weaponized against victims) and false positives behind shared NAT/proxies. Keep a human in the loop for permanent actions. Preserve evidence (logs, request samples) before acting.

## 6. Information leakage inventory
Things to find and remove (these directly power attacker reconnaissance):
- Verbose error pages, stack traces, SQL errors, framework debug pages, `phpinfo`, Django/Rails/Laravel debug, Spring actuator, Flask/Werkzeug debugger, GraphQL introspection/suggestions in prod where not intended
- Server/framework banners and version headers (`Server`, `X-Powered-By`, `X-AspNet-Version`, meta generator tags)
- Comments in HTML/JS/CSS, source maps (`*.map`) exposing source, client-side config with secrets/internal URLs/keys
- Default/sample content, admin consoles, status pages (`/server-status`, `/status`, `/metrics`, `/actuator`, `/phpmyadmin`, `/console`), API docs (Swagger/OpenAPI UI) on production
- Backup/temp/VCS/IDE files: `.git/`, `.svn/`, `.env`, `*.bak`, `*.old`, `*~`, `*.swp`, `*.sql`, `*.zip`, `.DS_Store`, `config.php.save`
- Directory listings, `robots.txt` that advertises sensitive paths (don't list secrets; block via auth, not obscurity)
- User/account enumeration through differing messages, timing, response size, redirects
- Verbose API responses: extra fields (hashes, internal IDs, flags), over-fetching, internal IPs/hostnames
- File metadata (EXIF, document author), cache headers exposing private data, predictable temp URLs
- Debug parameters/hidden functionality enabled in production

## 7. Hardening steps by leak type
- **Banners**: nginx `server_tokens off;` (and optionally remove `Server` via module), Apache `ServerTokens Prod`/`ServerSignature Off`, Express `app.disable('x-powered-by')` or helmet, PHP `expose_php=Off`, ASP.NET `<httpRuntime enableVersionHeader="false"/>` and remove `X-Powered-By` in IIS.
- **Source maps/comments**: don't deploy `.map` publicly (or restrict to authenticated/IP); strip comments in the production build.
- **Dotfiles/backups**: deny `location ~ /\.(?!well-known)` and common backup extensions at the web server; build artifacts must only include whitelisted files (use Docker multi-stage + `COPY` of the dist dir, `.dockerignore`).
- **Docs/status endpoints**: disable in prod or bind to an internal interface/authenticated admin network.
- **Enumeration**: unify responses and timing (`03`); use opaque IDs; rate-limit lookups.
- **API output**: explicit response schemas; never serialize ORM objects directly.
- **Metadata**: strip EXIF/doc properties from user uploads and generated files.
- **Errors**: see §1.

## 8. Secrets hygiene
- No secrets in source control, images, client bundles, logs, or error messages. Use a secrets manager (Vault, cloud KMS/Secrets Manager, Doppler, SOPS-encrypted files) and inject at runtime; short-lived credentials where possible.
- Pre-commit and CI **secret scanning** (gitleaks, trufflehog); rotate immediately on any exposure; scrub history if leaked.
- Separate secrets per environment; least-privilege API keys; rotation schedule and ownership.

## 9. Incident readiness
Have a one-page runbook: who is on call, how to revoke sessions/tokens/keys, how to take a feature or the whole site offline, how to preserve logs, who to notify (legal/users/regulators), and post-incident review. Practice it. Keep backups tested and **immutable/offline copies** for ransomware recovery.

## 10. Checklist
- [ ] Generic error pages + correlation IDs; debug off; catch-all handlers fail closed
- [ ] Auth/session/authz/validation/transaction events logged with full context
- [ ] Logs redacted, injection-safe, shipped off-host, access-controlled
- [ ] Alerts defined for auth anomalies, tamper signals, invalid tokens, business anomalies
- [ ] Automated responses are proportionate and don't enable self-DoS
- [ ] Banners, source maps, comments, backups, dotfiles, docs/status endpoints removed/blocked
- [ ] Secrets in a manager; scanning in CI; rotation plan
- [ ] Incident runbook + tested backups
