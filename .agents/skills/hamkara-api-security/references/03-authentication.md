# 03 — Authentication
(WAHH Ch.6 "Attacking Authentication" → "Securing Authentication"; modernized)

## Contents
1. Credentials & password policy
2. Password storage
3. Login flow
4. Brute-force / credential-stuffing defense
5. Multi-factor & passkeys
6. Registration & usernames
7. Password change
8. Account recovery
9. Remember-me
10. Multistage login and fail-open bugs
11. Impersonation / admin features
12. OAuth/OIDC/SSO notes
13. Monitoring
14. Checklist

## 1. Credentials & password policy  [MODERN]
The book recommends complexity rules and periodic expiry. Current guidance (NIST SP 800-63B) is better:
- Minimum length ≥ 8 (prefer 12–15 for single-factor); allow **at least 64** characters; allow all printable Unicode and spaces; never truncate or silently alter.
- Check candidates against a **breached/common-password list** (e.g., k-anonymity range API of a breach corpus, or a local list) and against the username/email/app name.
- Do **not** force arbitrary composition rules or scheduled rotation; force change only on evidence of compromise.
- Allow paste and password managers (no `autocomplete=off` on password fields).
- Compare passwords in full, case-sensitively, without filtering characters.

## 2. Password storage  [MODERN]
The book suggests salted SHA-256. Fast hashes are inappropriate now. Use a **memory-hard password hash**:
- **Argon2id** preferred (OWASP minimum guidance: ≥19 MiB memory, ≥2 iterations, parallelism 1; or higher memory with fewer iterations; tune to ~100–500 ms on your hardware).
- Else **scrypt**, or **bcrypt** with cost ≥ 12 (note bcrypt's 72-byte input limit; pre-hash only with a careful, reviewed scheme).
- Unique random salt per password (libraries do this); store parameters in the hash string so you can upgrade; rehash on login when parameters are outdated.
- Optional **pepper** (server-side secret in a KMS/HSM/secret store, not in the DB) via HMAC before hashing; plan for rotation.
- Never encrypt passwords reversibly; never log them; never email them.
- Constant-time comparison where you compare secrets/tokens yourself.

## 3. Login flow
- Credentials only via **POST over TLS**; never in URL, never echoed back, never in redirect parameters or cookies.
- Serve the login *form itself* over HTTPS (not just the submit) and set HSTS.
- **Uniform failure behavior**: same message, same HTTP status, same response size and **similar timing** whether the username exists or not (run a dummy hash for unknown users). Also uniform for locked/disabled accounts unless you deliberately accept the enumeration risk.
- Don't reveal which factor failed. Don't differentiate "user not found" vs "wrong password" in UI, API, logs visible to users, or password-reset flows.
- On success: **issue a fresh session ID** (invalidate any pre-login one) — see `04`.
- Wrap all authentication logic in catch-all handlers that **deny and destroy session state** on any unexpected exception (prevents fail-open).

## 4. Brute-force / credential-stuffing defense
Apply several, since each alone has gaps:
- Rate-limit per account **and** per IP/subnet/device fingerprint **and** globally (distributed attacks hit many accounts with few attempts each).
- Progressive delay / temporary lockout (e.g., exponential backoff) rather than permanent lockout (which becomes a DoS tool); notify the user of lockouts.
- Challenge (CAPTCHA/proof-of-work) after N failures; block known-breached credentials at login.
- Detect credential stuffing: spikes in failures across many accounts, same password across accounts, unusual ASN/geo/UA.
- Apply the same limits to **every** endpoint that validates a credential or secret: login, password change, reset, MFA code, API token, "remember me", security questions, change-email.
- MFA drastically reduces stuffing impact (§5).

## 5. Multi-factor and passkeys  [MODERN]
- Offer/require MFA for all users where feasible, always for admins. Prefer **WebAuthn/passkeys** (phishing-resistant) or TOTP; SMS only as weak fallback.
- MFA state is server-side: the session is "pre-MFA" until the second factor passes; every protected route requires the *post-MFA* flag.
- Rate-limit and expire MFA codes; one-time use; don't let attackers choose which factor to skip.
- Recovery codes: random, hashed in DB, one-time, shown once.
- Step-up re-authentication for sensitive actions (password/email change, payments, API-key creation).

## 6. Registration & usernames
- Usernames/emails unique **after normalization** (case-fold, Unicode normalize); collisions must not leak or merge accounts.
- Avoid predictable generated usernames/passwords; system-generated credentials must be high-entropy, single-use, time-limited, forced to change at first login, distributed over a secure channel.
- Prevent enumeration in registration ("email already exists") by sending the same response and handling the difference via email.
- Verify email ownership before trusting it for recovery or SSO linking.

## 7. Password change
- Require the **current password** (and re-auth/MFA); the account being changed comes from the **session**, never a hidden field/parameter.
- Same validation, rate-limit and uniform-error rules as login; ask for the new password twice only as UX.
- Invalidate other sessions and remember-me tokens after change; send a notification to the account's contact channel.

## 8. Account recovery
- Reset token: ≥128-bit CSPRNG, **single use**, short expiry (15–60 min), stored **hashed**, bound to the account, invalidated when a new one is requested or the password changes.
- Never auto-login from a reset link; never reveal whether the account exists; send only to the pre-registered address/channel.
- Don't use security questions or "hints"; if unavoidable, treat as weak and add friction.
- Token never in `Referer`-leaking pages: after loading the reset page, exchange it for a server-side state and avoid third-party resources on that page (`Referrer-Policy: no-referrer`).
- Reset must not bypass MFA; consider a cooling-off period for sensitive accounts; revoke all sessions after reset.
- Rate-limit requests and token guesses.

## 9. Remember-me
- Persist only a random, revocable token (selector + hashed validator) bound to the user and device, with its own expiry; never store username/password/role client-side.
- Treat sessions created via remember-me as lower assurance: require re-auth for sensitive actions.
- Revoke on logout, password change, and suspicious activity.

## 10. Multistage login and fail-open bugs
- Keep all stage state **server-side**; never trust hidden fields indicating "stage 1 passed" or the username carried between stages.
- Every stage first verifies that all prior stages completed for this session.
- Always walk through all stages and show one generic failure at the end so the attacker can't tell which stage failed.
- If a challenge varies (random question), the user must not be able to choose/reroll it; persist the question per account and beware the invalid-username difference (generate and persist a question for unknown names too).
- Review code for logic that grants access when a lookup returns null/empty, a flag is missing, or an exception is thrown. Default is deny.

## 11. Impersonation / admin features
"Log in as user" tools are a master key. Keep them out of the public application, restrict to authenticated, MFA-protected internal admins on a separate interface, log every use with actor, target and reason, and make sessions visibly flagged.

## 12. OAuth/OIDC/SSO notes  [MODERN]
Use a maintained library/IdP. Authorization Code flow + **PKCE**; verify `state` and `nonce`; validate redirect URIs by **exact match**; validate ID token signature, `iss`, `aud`, `exp`; don't use implicit flow; map accounts by the stable `sub` + issuer, not by unverified email; keep tokens out of URLs and logs.

## 13. Monitoring
Log (with user, IP, UA, request ID): login success/failure, lockouts, MFA events, password change/reset requests and completions, remember-me use, impersonation, new device. Alert on anomaly thresholds. Notify users of password/email/MFA changes and new-device logins.

## 14. Checklist
- [ ] Argon2id/bcrypt/scrypt with tuned params; no fast hashes; no plaintext/reversible storage
- [ ] Breached-password check; length ≥ 8 (≥64 allowed); no composition/rotation theatre
- [ ] Uniform login/reset/registration responses (message, status, size, timing)
- [ ] Rate limits on every credential-checking endpoint (account + IP + global)
- [ ] MFA available (WebAuthn/TOTP); required for admins; server-side MFA state
- [ ] Reset tokens: random, hashed, single-use, expiring; sessions revoked after reset
- [ ] Session regenerated on login; fail-closed exception handling
- [ ] No credentials in URLs/logs/redirects; HTTPS everywhere; HSTS
- [ ] Remember-me is a revocable random token
- [ ] Impersonation absent from public app or tightly controlled/audited
- [ ] Events logged and alerted; users notified of sensitive changes
