# 12 — Config: Security Headers, CSP, nginx, Apache, TLS, CORS, Rate Limits

> Values below target current mainstream guidance. Library/server option names and TLS recommendations drift: **confirm against the official docs (and Mozilla's SSL Configuration Generator for TLS)** for the versions in use, and test in staging. State the targeted versions in your output.

## Contents
1. Header baseline (what and why)
2. CSP rollout
3. nginx hardened server block
4. Apache hardening
5. TLS settings
6. CORS allow-list
7. Rate limiting and size/time limits
8. Cache control for sensitive responses
9. Verification commands

## 1. Header baseline
| Header | Value | Purpose / caveat |
|---|---|---|
| `Strict-Transport-Security` | `max-age=63072000; includeSubDomains; preload` | Forces HTTPS. **Roll out**: start `max-age=300`→`86400`→`31536000`+ after confirming every subdomain serves HTTPS; only add `preload` when ready to submit (removal is slow). |
| `Content-Security-Policy` | see §2 | Main XSS second layer; also `frame-ancestors`, `form-action`, `base-uri`. |
| `X-Content-Type-Options` | `nosniff` | Stops MIME sniffing into script/HTML. |
| `Referrer-Policy` | `strict-origin-when-cross-origin` (or `no-referrer` for sensitive pages) | Prevents URL/token leakage in `Referer`. |
| `Permissions-Policy` | `geolocation=(), camera=(), microphone=(), payment=(), usb=(), interest-cohort=()` (tailor) | Disable unneeded browser features. |
| `Cross-Origin-Opener-Policy` | `same-origin` | Isolates browsing context group (blocks cross-window attacks). May break OAuth popups—test. |
| `Cross-Origin-Resource-Policy` | `same-origin` (or `same-site`) | Prevents other sites from embedding your resources. Use `cross-origin` for public assets/CDN. |
| `Cross-Origin-Embedder-Policy` | `require-corp` only if you need cross-origin isolation | Often breaks third-party embeds; not a baseline. |
| `X-Frame-Options` | `DENY` (or `SAMEORIGIN`) | Legacy clickjacking defense; CSP `frame-ancestors` is the modern one—send both. |
| `Cache-Control` | `no-store` on authenticated/sensitive responses | See §8. |
| `X-XSS-Protection` | `0` (or omit) | The legacy auditor can introduce bugs; rely on CSP. |
| Remove | `Server` version, `X-Powered-By`, `X-AspNet-Version` | Less recon info. |
| `Clear-Site-Data` | `"cache","cookies","storage"` on logout response | Wipe client state. |
Apply to **all** responses including errors (`always` in nginx/Apache) and static files.

## 2. CSP rollout
1. Inventory scripts/styles/images/fonts/frames/connect targets; remove inline handlers (`onclick=`) and inline `<script>` or give them per-response **nonces**.
2. Start with `Content-Security-Policy-Report-Only` and a `report-to`/`report-uri` endpoint; watch violations for 1–2 weeks.
3. Enforce. Keep `object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'`.
4. Policy template (nonce generated per response by the app, **not** static in nginx):
```
default-src 'self';
script-src 'nonce-{NONCE}' 'strict-dynamic';
style-src 'self';           # add 'nonce-{NONCE}' if inline styles unavoidable
img-src 'self' data:;
font-src 'self';
connect-src 'self';
frame-src 'none';
object-src 'none';
base-uri 'none';
form-action 'self';
frame-ancestors 'none';
upgrade-insecure-requests
```
5. For static sites without server-side templating, use **hash-based** CSP (`'sha256-…'`) for the few inline scripts, or move them to files.
6. Add `require-trusted-types-for 'script'` once DOM sinks are cleaned up.
7. Avoid broad allow-lists (`*.googleapis.com`, CDNs hosting JSONP/Angular) — they are commonly bypassable.

## 3. nginx hardened server block
```nginx
# /etc/nginx/nginx.conf (http context)
server_tokens off;
client_max_body_size 1m;            # raise only on upload routes
client_body_buffer_size 16k;
client_header_buffer_size 4k;
large_client_header_buffers 4 8k;
client_body_timeout 10s;
client_header_timeout 10s;
send_timeout 15s;
keepalive_timeout 15s;
reset_timedout_connection on;

limit_req_zone  $binary_remote_addr zone=general:10m rate=20r/s;
limit_req_zone  $binary_remote_addr zone=login:10m   rate=5r/m;
limit_conn_zone $binary_remote_addr zone=perip:10m;

# only if behind a trusted proxy/CDN (use their published ranges):
# set_real_ip_from 203.0.113.0/24; real_ip_header X-Forwarded-For; real_ip_recursive on;

# catch-all: unknown Host never reaches the app
server { listen 80 default_server; listen 443 ssl default_server;
         ssl_reject_handshake on; return 444; }

server {
  listen 80;
  server_name app.example.com;
  return 301 https://$host$request_uri;
}

server {
  listen 443 ssl;
  http2 on;
  server_name app.example.com;

  ssl_certificate     /etc/ssl/app/fullchain.pem;
  ssl_certificate_key /etc/ssl/app/privkey.pem;
  include /etc/nginx/snippets/tls.conf;           # §5

  include /etc/nginx/snippets/security-headers.conf;   # repeat in any location that sets its own add_header

  limit_conn perip 30;
  limit_req  zone=general burst=40 nodelay;

  # method allow-list
  if ($request_method !~ ^(GET|HEAD|POST|PUT|PATCH|DELETE|OPTIONS)$) { return 405; }

  # never serve dotfiles (except ACME), VCS, backups, configs, source maps
  location ~ /\.(?!well-known/) { deny all; return 404; }
  location ~* \.(?:bak|old|orig|save|swp|sql|dump|log|ini|env|conf|yml|yaml|toml|map|zip|tar|gz)$ { deny all; return 404; }

  location = /login {
    limit_req zone=login burst=5 nodelay;
    include /etc/nginx/snippets/security-headers.conf;
    proxy_pass http://app_upstream;
    include /etc/nginx/snippets/proxy.conf;
  }

  location / {
    proxy_pass http://app_upstream;
    include /etc/nginx/snippets/proxy.conf;
  }
}
```
`snippets/security-headers.conf`:
```nginx
add_header Strict-Transport-Security "max-age=63072000; includeSubDomains; preload" always;
add_header X-Content-Type-Options "nosniff" always;
add_header X-Frame-Options "DENY" always;
add_header Referrer-Policy "strict-origin-when-cross-origin" always;
add_header Permissions-Policy "geolocation=(), camera=(), microphone=(), payment=()" always;
add_header Cross-Origin-Opener-Policy "same-origin" always;
add_header Cross-Origin-Resource-Policy "same-origin" always;
# CSP with per-response nonce should be set by the application. For static sites:
# add_header Content-Security-Policy "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'" always;
```
`snippets/proxy.conf`:
```nginx
proxy_http_version 1.1;
proxy_set_header Host $host;
proxy_set_header X-Real-IP $remote_addr;
proxy_set_header X-Forwarded-For $remote_addr;      # overwrite; don't append client-supplied values unless behind trusted proxy
proxy_set_header X-Forwarded-Proto $scheme;
proxy_set_header Connection "";                      # avoid hop-by-hop tricks
proxy_set_header Upgrade "";                         # set explicitly only on WebSocket locations
proxy_hide_header X-Powered-By;
proxy_hide_header Server;
proxy_read_timeout 30s;
proxy_connect_timeout 5s;
proxy_request_buffering on;
```
Notes: nginx `add_header` in a child block **replaces** (not merges) parent headers — hence the include in each location. Don't forward user-supplied `X-Forwarded-*`/`X-User`-style headers to the app unless your proxy chain sanitizes them. Reject ambiguous requests (both `Content-Length` and `Transfer-Encoding`) — modern nginx does; keep it patched, use HTTP/2 or 1.1 consistently to the back-end (`16`, smuggling).

## 4. Apache hardening
```apache
ServerTokens Prod
ServerSignature Off
TraceEnable Off
FileETag None
Timeout 20
KeepAliveTimeout 5
LimitRequestBody 1048576
LimitRequestFields 50
LimitRequestFieldSize 8190
LimitRequestLine 8190
RequestReadTimeout header=10-20,MinRate=500 body=20,MinRate=500   # mod_reqtimeout (slow-client defense)

<Directory />
  Options None
  AllowOverride None
  Require all denied
</Directory>
<Directory "/var/www/app/public">
  Options -Indexes -Includes -ExecCGI -FollowSymLinks +SymLinksIfOwnerMatch
  AllowOverride None
  Require all granted
</Directory>
<FilesMatch "(^\.|\.(bak|old|orig|save|swp|sql|log|ini|env|conf|ya?ml|map)$)">
  Require all denied
</FilesMatch>
<LimitExcept GET HEAD POST>
  Require all denied      # extend list if the API uses PUT/PATCH/DELETE
</LimitExcept>

Header always set Strict-Transport-Security "max-age=63072000; includeSubDomains; preload"
Header always set X-Content-Type-Options "nosniff"
Header always set X-Frame-Options "DENY"
Header always set Referrer-Policy "strict-origin-when-cross-origin"
Header always set Permissions-Policy "geolocation=(), camera=(), microphone=()"
Header always unset X-Powered-By
Header edit Set-Cookie ^(.*)$ "$1; HttpOnly; Secure; SameSite=Lax"   # only if the app can't set flags itself; avoid duplicating
```
Disable unneeded modules (`autoindex`, `status`, `info`, `userdir`, `cgi`, `dav*`, `proxy_*` if unused). Run as an unprivileged user. For WAF: ModSecurity v3 or Coraza + OWASP Core Rule Set (start in DetectionOnly, tune, then enforce).

## 5. TLS settings (`snippets/tls.conf`)
```nginx
ssl_protocols TLSv1.2 TLSv1.3;
ssl_ciphers ECDHE-ECDSA-AES128-GCM-SHA256:ECDHE-RSA-AES128-GCM-SHA256:ECDHE-ECDSA-AES256-GCM-SHA384:ECDHE-RSA-AES256-GCM-SHA384:ECDHE-ECDSA-CHACHA20-POLY1305:ECDHE-RSA-CHACHA20-POLY1305;
ssl_prefer_server_ciphers off;
ssl_session_timeout 1d;
ssl_session_cache shared:SSL:10m;
ssl_session_tickets off;
ssl_ecdh_curve X25519:prime256v1:secp384r1;
# OCSP stapling: enable only if your CA still publishes OCSP (some CAs have retired it)
# ssl_stapling on; ssl_stapling_verify on; resolver 1.1.1.1 9.9.9.9 valid=300s;
```
- Certificates: automate (ACME/Let's Encrypt or cloud-managed), ECDSA P-256 or RSA ≥2048, short renewals, monitor expiry, add **CAA** DNS records; protect private keys (0600, root-owned, never in repo/images).
- Optional: TLS 1.3-only for modern-client-only services; mTLS for service-to-service and admin endpoints.
- Redirect all HTTP→HTTPS; HSTS; no mixed content (CSP `upgrade-insecure-requests`).
- Apache: `SSLProtocol -all +TLSv1.2 +TLSv1.3`, `SSLHonorCipherOrder off`, `SSLSessionTickets off`.
- Verify the configured protocol bounds and certificate policy against the approved deployment. Use recorded handshakes and the effective ingress configuration as evidence.

## 6. CORS allow-list
Default: **no CORS headers**. If a separate front-end origin needs API access:
```nginx
map $http_origin $cors_origin {
  default "";
  "https://app.example.com"   $http_origin;
  "https://admin.example.com" $http_origin;
}
# inside the API location:
add_header Access-Control-Allow-Origin  $cors_origin always;   # empty value => header omitted
add_header Access-Control-Allow-Credentials "true" always;      # only with exact origins
add_header Access-Control-Allow-Methods "GET, POST, PUT, PATCH, DELETE" always;
add_header Access-Control-Allow-Headers "Content-Type, Authorization, X-CSRF-Token" always;
add_header Access-Control-Max-Age 600 always;
add_header Vary Origin always;
```
Prefer implementing CORS in the application framework's vetted middleware with the same exact-match list. Never: `*` + credentials, reflecting any `Origin`, regex like `.*example.com` (matches `evilexample.com`), allowing `null`.

## 7. Rate limiting and size/time limits
Typical starting values (tune with real traffic):
- Login/credential endpoints: 5–10 attempts/min/IP **and** per-account counters in the app.
- Password reset / MFA / signup: 3–5/hour/account+IP.
- General API: 10–50 req/s/IP with burst, plus per-user/API-key quotas.
- Body size: 1 MB default; 10–50 MB only on upload routes; JSON depth ≤ 20; multipart parts ≤ 20.
- Timeouts: header/body read 10–20 s, upstream 30 s, per-request execution caps in the app.
- Concurrency: per-IP connection limit; global worker/queue bounds; return `429` with `Retry-After`.
Edge/CDN rate limiting and bot management in addition; the app must still enforce its own per-account limits.

## 8. Cache control for sensitive responses
```
Cache-Control: no-store
Pragma: no-cache      (legacy)
```
Apply to authenticated HTML/JSON, account pages, tokens, downloads of private data. Static, versioned assets: `Cache-Control: public, max-age=31536000, immutable`. Add `Vary: Cookie`/`Authorization` where responses differ per user and caching is otherwise allowed; never cache personalized content in shared caches (cache poisoning/deception).

## 9. Verify effective settings

Review the effective proxy configuration. Use known local routes to capture expected response headers, or use approved evidence from deployment verification. Analyze a saved HTTP header block with the offline helper.

```text
python scripts/audit_headers.py headers.txt
```

Use `--https` when the captured response came from the HTTPS entry point, and `--expect-same-origin` for HamKara API responses. Check default and non-production host routing from config and the intended public route inventory.
