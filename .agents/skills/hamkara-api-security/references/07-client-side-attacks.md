# 07 — Client-Side Attacks (attacks on users)
(WAHH Ch.12 XSS, Ch.13 "Attacking Users: Other Techniques" — prevention parts; modernized)

## Contents
1. XSS prevention
2. CSP (Content Security Policy)
3. CSRF
4. UI redress / clickjacking
5. Cross-domain data capture, JSON hijacking
6. Same-origin policy, CORS, postMessage
7. Header, cookie, redirect injection
8. Open redirects
9. Local storage & privacy
10. Browser-level/network attacks
11. Third-party code
12. Checklist

## 1. XSS prevention
XSS (reflected, stored, DOM-based) lets an attacker run script as the victim: act as them, read page data, capture input, bypass CSRF defenses. It is the most common way to defeat other controls, so treat it as critical.

**Server-rendered output**
- Use an **auto-escaping** template engine and never use the "raw/safe/unescaped" escape hatches (`|safe`, `{!! !!}`, `<%- %>`, `v-html`, `dangerouslySetInnerHTML`, `[innerHTML]`, `@Html.Raw`, `th:utext`) with user data.
- Escape for the **exact context** (see `02` §5): HTML body, quoted attribute, URL, JS data via JSON, CSS. Always quote attributes. Never place user data into `<script>` blocks, inline event handlers (`onclick="..."`), `style`, or unquoted attributes.
- For URLs in `href/src/action`, **allow-list schemes** (`http`, `https`, `mailto`) — block `javascript:`, `data:`, `vbscript:`.
- Send correct `Content-Type` with charset, and `X-Content-Type-Options: nosniff`, so responses aren't sniffed into HTML.
- Where users author rich content, sanitize with a maintained allow-list sanitizer (**DOMPurify** on the client, **bleach/nh3**, **sanitize-html**, **OWASP Java HTML Sanitizer**) at output time, with a minimal tag/attribute set; don't write your own regex sanitizer.
- Validate input too (defense in depth) but remember validation ≠ encoding.

**DOM-based XSS (client code)**
- Treat `location.*`, `document.referrer`, `window.name`, `postMessage` data, storage, and fetched JSON as untrusted **sources**.
- Avoid dangerous **sinks**: `innerHTML`, `outerHTML`, `insertAdjacentHTML`, `document.write`, `eval`, `new Function`, `setTimeout/Interval(string)`, `script.src/text`, `location = ...`, `a.href = ...` from input, jQuery `.html()`/`$(userString)`.
- Use `textContent`/`setAttribute` with validated values, framework bindings that escape, and **Trusted Types** (`require-trusted-types-for 'script'`) to make unsafe sinks fail closed.
- Never build HTML by string concatenation in JS; build DOM nodes.

**Cookie damage control**: `HttpOnly` on session cookies (doesn't stop XSS actions, but stops simple token theft).

## 2. CSP (Content Security Policy)  [MODERN]
A strict CSP is the best second layer against XSS. Prefer a **nonce- or hash-based** policy over host allow-lists (allow-lists of CDNs are routinely bypassable):
```
Content-Security-Policy:
  default-src 'self';
  script-src 'nonce-<random-per-response>' 'strict-dynamic';
  object-src 'none'; base-uri 'none';
  frame-ancestors 'none'; form-action 'self';
  img-src 'self' data:; style-src 'self'; connect-src 'self';
  upgrade-insecure-requests
```
- Generate a fresh **unpredictable nonce per response**; put it on legitimate `<script nonce>` tags; remove inline handlers and `javascript:` URLs.
- Roll out with `Content-Security-Policy-Report-Only` + a report endpoint, fix violations, then enforce.
- Avoid `'unsafe-inline'`/`'unsafe-eval'` for scripts. Styles can be relaxed last (`style-src 'self' 'nonce-…'`).
- CSP is *defense in depth*; it doesn't excuse unescaped output.

## 3. CSRF
A forged cross-site request rides the victim's cookies. Defend state-changing requests (POST/PUT/PATCH/DELETE, and **never** change state on GET):
1. **SameSite cookies** (`Lax`/`Strict`) — baseline, not sufficient alone (same-site subdomain attacks, older browsers, method quirks).
2. **Anti-CSRF token**: unpredictable, per-session (or per-request for high risk), bound to the session, sent in a hidden field or custom header, **validated server-side**, rejected if missing. Not in the URL. Signed double-submit must be HMAC-bound to the session ID; naive cookie==param double-submit is overwritable via subdomains.
3. **Origin / `Sec-Fetch-Site`** verification: reject cross-site unsafe requests; don't depend on `Referer` alone.
4. **Custom header requirement** for JSON/XHR APIs (`X-Requested-With`-style) + strict CORS, since cross-site forms can't set it without a CORS preflight; ensure content-type enforcement (reject `text/plain` forms posing as JSON).
5. **Re-authentication/confirmation** for critical actions (funds, email/password change).
6. Protect **login** and **logout** forms against CSRF too (login CSRF can bind the victim to the attacker's account).
7. APIs authenticated by bearer tokens in `Authorization` headers (not cookies) aren't CSRF-prone, but check token storage XSS risk.
Use the framework's built-in CSRF protection (Django, Rails, Spring Security, ASP.NET antiforgery, Laravel, `csrf-csrf`/`lusca` for Node) and don't disable it.

## 4. UI redress / clickjacking
Forbid framing: `Content-Security-Policy: frame-ancestors 'none'` (or `'self'` / specific origins) **plus** legacy `X-Frame-Options: DENY|SAMEORIGIN`. JavaScript frame-busting is unreliable. For widgets that must be embedded, serve them from a dedicated origin with no session power, and require explicit user gestures for sensitive actions (and re-auth for critical ones). Also `SameSite` cookies reduce framed authenticated actions.

## 5. Cross-domain data capture, JSON hijacking
- Attackers can try to capture data by injecting partial HTML/CSS (dangling markup, CSS selectors reading attribute values) — prevented by consistent output encoding, CSP (`img-src`, `style-src`, `form-action`, `base-uri`), and not reflecting secrets next to attacker-controlled content.
- **JSON/JSONP**: don't expose sensitive data via JSONP or executable-script endpoints; return JSON objects (not bare arrays) with `Content-Type: application/json`, require a custom header/POST, use `nosniff`, and rely on SOP/CORS correctly. Remove JSONP.

## 6. Same-origin policy, CORS, postMessage
- **CORS**: default is *no* CORS. If cross-origin access is required: exact **origin allow-list** (match scheme+host+port from a fixed list); echo the matched origin only (never `*` with credentials, never reflect arbitrary `Origin`, never trust `null`); add `Vary: Origin`; restrict methods/headers; short `Access-Control-Max-Age`; never allow credentials broadly.
- **postMessage**: always specify a concrete `targetOrigin` (not `*`) when sending sensitive data; **verify `event.origin`** (and `event.source`) before acting; validate message schema.
- Browser extensions/plugins (Flash, Silverlight, Java applets) are obsolete — don't depend on them; their cross-domain policy files historically widened SOP dangerously.
- Proxy-style endpoints ("fetch this URL for me") can break SOP guarantees and enable SSRF — avoid or lock to allow-lists (`06` §8).

## 7. Header, cookie and redirect injection
- **HTTP header injection / response splitting**: reject CR/LF in any value placed into response headers (redirect `Location`, `Set-Cookie`, custom headers); use the framework's header/redirect APIs which reject them.
- **Cookie injection**: don't let user input flow into `Set-Cookie`; prefer `__Host-` cookies to resist overwrite from sibling hosts.
- **Client-side parameter pollution / SQL injection (HTML5 DB)**: encode values in client-built URLs; use parameter binding in WebSQL/IndexedDB wrappers.

## 8. Open redirects
Redirecting to a user-supplied URL enables phishing and OAuth token theft. Prefer **server-side map**: `?next=dashboard` → known path. Otherwise accept only **relative paths** that begin with a single `/` (reject `//host`, `/\host`, `http:`, encoded forms) after parsing, or a host allow-list compared on the *parsed* URL. For external links, show an interstitial warning. Validate on both the redirect issuer and consumer; never put tokens in the redirect URL.

## 9. Local storage & privacy
- Don't store secrets, session tokens, PII or sensitive state in `localStorage`/`sessionStorage`/IndexedDB/Cache API; any XSS can read them.
- Sensitive pages: `Cache-Control: no-store`, `Pragma: no-cache`; avoid caching authenticated content in shared proxies.
- Avoid persistent cookies for sensitive data; clear client state on logout (`Clear-Site-Data: "cache", "cookies", "storage"` on logout).
- `Referrer-Policy: strict-origin-when-cross-origin` (or `no-referrer` on sensitive pages) to avoid URL leakage.
- Autocomplete: mark one-time codes/credit-card fields appropriately (`autocomplete="one-time-code"`, `cc-number` with care), `autocomplete="off"` for sensitive non-password fields where policy demands (browsers may ignore it for passwords by design).

## 10. Browser-level and network attacks
- **MITM / SSL stripping**: HTTPS everywhere + HSTS (with `includeSubDomains`, consider preload once ready).
- **DNS rebinding / local-network access**: validate the `Host` header against an allow-list on every internal/dev service; require auth even on localhost/admin ports; don't bind dev servers to `0.0.0.0` in production.
- **Browser exploitation, keylogging, history stealing**: mostly outside app control; reduce with CSP, SRI, no third-party scripts on sensitive pages, `Permissions-Policy`, `Cross-Origin-Opener-Policy`, short sessions.

## 11. Third-party code
Every third-party script runs with your origin's authority. Minimize and review; self-host where possible; pin versions and use **Subresource Integrity** (`integrity=` + `crossorigin`); load analytics/ads on pages without sensitive actions or in sandboxed iframes (`sandbox`, separate origin); keep the CSP tight; monitor for supply-chain changes.

## 12. Checklist
- [ ] Auto-escaping on; no raw/unsafe rendering of user data; DOM sinks avoided; Trusted Types where possible
- [ ] Strict nonce-based CSP deployed (Report-Only → enforce)
- [ ] CSRF: SameSite + token + Origin/Fetch-Metadata checks; no state change on GET
- [ ] `frame-ancestors` + `X-Frame-Options`
- [ ] CORS exact allow-list; postMessage origin checks; no JSONP
- [ ] CR/LF rejected in headers/redirects; open redirects eliminated
- [ ] No secrets in web storage; `no-store` on sensitive pages; `Clear-Site-Data` on logout
- [ ] HSTS; `Host` header validation; SRI for third-party scripts
