# 04 — Session Management
(WAHH Ch.7 "Attacking Session Management" → "Securing Session Management"; modernized)

## Contents
1. Token generation
2. Cookie attributes
3. Lifecycle: fixation, rotation, timeout, logout
4. Transport and exposure
5. Cookie scope and sibling domains
6. Stateless tokens / JWT  [MODERN]
7. Client-held state (if unavoidable)
8. CSRF coupling
9. Monitoring
10. Checklist

## 1. Token generation
- A session token is only a **lookup key** to server-side state. It contains no user data, role, timestamp, or structure — not even "obfuscated" or encoded. All meaning lives in the server-side session record.
- Generate with a **cryptographically secure RNG** (`secrets.token_urlsafe(32)`, `crypto.randomBytes(32)`, `SecureRandom`, `RandomNumberGenerator`, `/dev/urandom`). ≥128 bits of entropy; 256 bits is cheap.
- Assume any RNG not documented as cryptographically secure is predictable (e.g., `java.util.Random`, `Math.random`, `rand()`, `mt_rand`, `random.random`).
- The book's belt-and-braces idea: mix request-specific entropy (time, IP, UA) with the random value and a server secret, then hash. A correct CSPRNG already suffices; this is only defense against a *broken* RNG. The thought experiment remains useful: "if my RNG returned a constant, could an attacker predict others' tokens?"
- Prefer framework session middleware over custom code. Store session data server-side (Redis/DB), with TTLs.
- Never put the token in the URL, a hidden field that is echoed in links, or a log line.

## 2. Cookie attributes
```
Set-Cookie: __Host-sid=<token>; Path=/; Secure; HttpOnly; SameSite=Lax; Max-Age=...
```
- `Secure`: only over HTTPS. `HttpOnly`: unreadable by JS (limits XSS token theft; XSS can still act as the user).
- `SameSite=Lax` default; `Strict` for high-risk apps (note: breaks inbound-link login continuity); `None` only for deliberate cross-site embedding (requires `Secure`).
- `__Host-` prefix: forces `Secure`, `Path=/`, **no `Domain`** — host-locked, blocks subdomain/sibling overwrite.
- Omit `Domain` unless truly needed (setting it exposes the cookie to all subdomains).
- Use a non-descriptive name; don't put sensitive data in any cookie.
- Set explicit expiry rather than relying on browser-session lifetime for persistent logins.

## 3. Lifecycle
**Fixation defense**: issue a **new** session ID on login, on privilege change (role change, MFA completion, impersonation start/stop), and ideally on password change; invalidate the old one server-side. Reject session IDs the server did not issue — don't "adopt" an unknown ID; cancel the cookie and send the user to the start.
**Timeouts**: both **idle** (e.g., 10–30 min for sensitive apps; longer for low-risk) and **absolute** (e.g., 8–24 h; shorter for admin). Enforce server-side; the cookie expiry alone isn't enforcement.
**Logout**: destroys the server-side session, clears the cookie, and works from every page; it's a POST (CSRF-protected) or at least non-GET. Optionally offer "log out everywhere".
**Concurrent sessions**: decide policy. The book suggests one session per user with an alert on the old token; many products prefer listing active sessions with remote revoke. Either way, support revocation and show recent activity.
**Re-authentication/step-up** for critical actions (funds, email/password change, key creation).
**Privilege binding**: authorization data is looked up per request from server state; don't cache role in the token.

## 4. Transport and exposure
- HTTPS for **every** page including static resources and error pages; HSTS. If an HTTP listener exists, it only redirects, and cookies are `Secure` so they are never sent over it.
- Tokens must not appear in: URLs/query strings, `Referer` (use `Referrer-Policy`), access logs, error pages, analytics, support/admin screens (admin tools show owner details, not the token).
- Scrub tokens in logging middleware and APM breadcrumbs.
- Disable caching of authenticated responses: `Cache-Control: no-store` (also stops shared-proxy leaks).

## 5. Cookie scope and sibling domains
Overly broad `Domain=.example.com` lets any subdomain (including forgotten, third-party-hosted, or takeover-able ones) read/overwrite the cookie. Keep session cookies host-only (`__Host-`), inventory subdomains, remove dangling DNS records, never host untrusted content (user uploads, blogs) on a sibling subdomain of the app. Cookie injection from a sibling can enable fixation or CSRF-token overwrite.

## 6. Stateless tokens / JWT  [MODERN]
For browser-facing apps prefer **server-side sessions** (revocable, small). If JWT/opaque API tokens are required:
- Pin the algorithm server-side (never trust the `alg` header; reject `none`); use asymmetric (RS256/ES256/EdDSA) when multiple verifiers exist; strong HMAC key (≥256-bit random) otherwise.
- Validate `iss`, `aud`, `exp`, `nbf`, signature, and key ID against a trusted JWKS; reject unexpected `typ`.
- Short-lived access tokens (5–15 min) + rotating refresh tokens with reuse detection; maintain a revocation/denylist or token-version per user.
- Don't put secrets/PII in the payload (it's readable). Don't use JWT as a session store for things that must be revocable instantly.
- Store in `HttpOnly; Secure; SameSite` cookies for browsers; avoid `localStorage` (any XSS reads it).

## 7. Client-held state (if unavoidable)
If state must round-trip through the client (the book discusses ViewState-style blobs and encrypted tokens), it must be **authenticated encryption** (AES-GCM, ChaCha20-Poly1305) or HMAC-signed with a server-only key, bound to the user/session and a purpose, with expiry — and the server must **still validate the contents**. Avoid unauthenticated modes (ECB/CBC without MAC) — they allow tampering, block swapping and padding-oracle attacks. Rotate keys; use a KMS.

## 8. CSRF coupling
Cookies are sent automatically by the browser, which is the root of CSRF. Defend with SameSite + anti-CSRF tokens + Origin/Fetch-Metadata checks (see `07`). Require re-auth or confirmation for critical actions. Remember XSS defeats all of these, so XSS prevention is part of session security.

## 9. Monitoring
Log session creation/destruction/rotation, invalid-token submissions (spikes indicate guessing), tokens used from sharply different IP/UA, and concurrent use. Alert on bursts of invalid tokens from one source.

## 10. Checklist
- [ ] Opaque CSPRNG token ≥128-bit; no embedded data
- [ ] Cookie: `Secure; HttpOnly; SameSite`; `__Host-`; no broad Domain
- [ ] Regenerate ID on login/privilege change; reject unknown IDs
- [ ] Idle + absolute timeout enforced server-side; logout destroys server state
- [ ] Never in URLs/logs; `no-store` on authenticated pages; HSTS
- [ ] Subdomain inventory; no untrusted content on sibling subdomains
- [ ] JWT (if used): pinned alg, full claim validation, short life, revocation
- [ ] Any client-held state is authenticated-encrypted/signed and re-validated
- [ ] Step-up auth on critical actions; anomaly alerts
