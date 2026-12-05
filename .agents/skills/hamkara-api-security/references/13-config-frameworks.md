# 13 — Config: Framework-Specific Hardening

> Framework APIs change between versions. Use these as the **target state**; confirm exact option names against the installed version's official docs (and run the framework's own checker where one exists). Replace `example.com` values.

## Contents
1. Node.js / Express
2. Python / Django
3. Python / Flask and FastAPI
4. Java / Spring Boot
5. .NET / ASP.NET Core
6. PHP / Laravel
7. Ruby on Rails
8. Cross-framework must-haves

## 1. Node.js / Express
```js
import express from 'express';
import helmet from 'helmet';
import session from 'express-session';
import { RedisStore } from 'connect-redis';
import rateLimit from 'express-rate-limit';
import crypto from 'node:crypto';
import argon2 from 'argon2';

const app = express();
app.disable('x-powered-by');
app.set('trust proxy', 1);              // exact number of proxies in front; never blanket `true`

// per-response CSP nonce
app.use((req, res, next) => { res.locals.cspNonce = crypto.randomBytes(16).toString('base64'); next(); });

app.use(helmet({
  contentSecurityPolicy: {
    useDefaults: false,
    directives: {
      defaultSrc: ["'self'"],
      scriptSrc: [(req, res) => `'nonce-${res.locals.cspNonce}'`, "'strict-dynamic'"],
      styleSrc: ["'self'"], imgSrc: ["'self'", 'data:'], connectSrc: ["'self'"],
      objectSrc: ["'none'"], baseUri: ["'none'"], frameAncestors: ["'none'"],
      formAction: ["'self'"], upgradeInsecureRequests: []
    }
  },
  hsts: { maxAge: 63072000, includeSubDomains: true, preload: true },
  frameguard: { action: 'deny' },
  referrerPolicy: { policy: 'strict-origin-when-cross-origin' },
  crossOriginOpenerPolicy: { policy: 'same-origin' },
  crossOriginResourcePolicy: { policy: 'same-origin' }
}));

app.use(express.json({ limit: '100kb' }));
app.use(express.urlencoded({ extended: false, limit: '100kb' }));

app.use(session({
  name: '__Host-sid',
  secret: process.env.SESSION_SECRETS.split(','),   // array allows rotation (newest first)
  store: new RedisStore({ client: redisClient, ttl: 1800 }),
  resave: false, saveUninitialized: false, rolling: true,
  cookie: { httpOnly: true, secure: true, sameSite: 'lax', path: '/', maxAge: 30 * 60 * 1000 }
}));

// CSRF: use a maintained library (e.g. csrf-csrf double-submit bound to session, or csrf-sync synchronizer token).
// `csurf` is deprecated/unmaintained. Verify the current package API in its docs.

const loginLimiter = rateLimit({ windowMs: 15 * 60 * 1000, limit: 10, standardHeaders: true, legacyHeaders: false });
app.post('/login', loginLimiter, async (req, res, next) => {
  try {
    // 1) look up user; if none, still run a dummy argon2.verify to equalize timing
    // 2) generic failure message & status
    // 3) on success: regenerate session to prevent fixation
    req.session.regenerate(err => { if (err) return next(err); req.session.uid = user.id; res.sendStatus(204); });
  } catch (e) { next(e); }
});

// password hashing
const hash = await argon2.hash(password, { type: argon2.argon2id, memoryCost: 19456, timeCost: 2, parallelism: 1 });
const ok = await argon2.verify(hash, password);

// last: generic error handler (no stack to client)
app.use((err, req, res, next) => { logger.error({ err, reqId: req.id }); res.status(500).json({ error: 'internal_error', id: req.id }); });
```
Also: validate bodies with Zod/Joi (reject unknown keys), never spread `req.body` into models, `npm ci --ignore-scripts` in CI where possible, `NODE_ENV=production`, no `--inspect` in prod, `express.static` only on a dedicated public dir (`{ dotfiles: 'ignore', index: false }`), `x-powered-by` off, pin `engines`, run `npm audit signatures`.

## 2. Python / Django (`settings/prod.py`)
```python
DEBUG = False
SECRET_KEY = env("DJANGO_SECRET_KEY")          # never in repo; use SECRET_KEY_FALLBACKS for rotation
ALLOWED_HOSTS = ["app.example.com"]
CSRF_TRUSTED_ORIGINS = ["https://app.example.com"]

SECURE_SSL_REDIRECT = True
SECURE_PROXY_SSL_HEADER = ("HTTP_X_FORWARDED_PROTO", "https")   # only if proxy sets AND strips this header
SECURE_HSTS_SECONDS = 63072000                                  # start small (3600), ramp up
SECURE_HSTS_INCLUDE_SUBDOMAINS = True
SECURE_HSTS_PRELOAD = True
SECURE_CONTENT_TYPE_NOSNIFF = True
SECURE_REFERRER_POLICY = "strict-origin-when-cross-origin"
SECURE_CROSS_ORIGIN_OPENER_POLICY = "same-origin"
X_FRAME_OPTIONS = "DENY"

SESSION_COOKIE_NAME = "__Host-sessionid"
SESSION_COOKIE_SECURE = True
SESSION_COOKIE_HTTPONLY = True
SESSION_COOKIE_SAMESITE = "Lax"
SESSION_COOKIE_AGE = 1800
SESSION_SAVE_EVERY_REQUEST = True               # sliding idle timeout; add an absolute limit in middleware
CSRF_COOKIE_NAME = "__Host-csrftoken"
CSRF_COOKIE_SECURE = True
CSRF_COOKIE_SAMESITE = "Lax"

PASSWORD_HASHERS = [
    "django.contrib.auth.hashers.Argon2PasswordHasher",     # pip install "django[argon2]"
    "django.contrib.auth.hashers.PBKDF2PasswordHasher",     # keep to verify/upgrade old hashes
]
AUTH_PASSWORD_VALIDATORS = [
    {"NAME": "django.contrib.auth.password_validation.UserAttributeSimilarityValidator"},
    {"NAME": "django.contrib.auth.password_validation.MinimumLengthValidator", "OPTIONS": {"min_length": 12}},
    {"NAME": "django.contrib.auth.password_validation.CommonPasswordValidator"},
    {"NAME": "django.contrib.auth.password_validation.NumericPasswordValidator"},
]
DATA_UPLOAD_MAX_MEMORY_SIZE = 1_000_000
FILE_UPLOAD_MAX_MEMORY_SIZE = 2_000_000
DATA_UPLOAD_MAX_NUMBER_FIELDS = 200
MEDIA_ROOT = "/srv/app-media"                   # outside code/static dir; never executable
LOGGING = {...}                                 # JSON logs, no secrets, ship off-host
```
- Run `python manage.py check --deploy` and fix every warning.
- Middleware order keeps `SecurityMiddleware` first; never `@csrf_exempt` without a documented alternative; avoid `mark_safe`/`|safe` on user data; prefer ORM; if raw SQL, use params (`cursor.execute(sql, [params])`).
- CSP: Django's newer releases include CSP support — otherwise `django-csp`; confirm for your version. Admin: move/restrict (VPN/IP allow-list + MFA), unique URL is not security.
- Rate limiting: `django-ratelimit` or edge; lockout: `django-axes`.

## 3. Python / Flask and FastAPI
**Flask**
```python
app.config.update(
    SECRET_KEY=os.environ["FLASK_SECRET_KEY"],
    SESSION_COOKIE_NAME="__Host-session", SESSION_COOKIE_SECURE=True,
    SESSION_COOKIE_HTTPONLY=True, SESSION_COOKIE_SAMESITE="Lax",
    PERMANENT_SESSION_LIFETIME=timedelta(minutes=30),
    MAX_CONTENT_LENGTH=2 * 1024 * 1024,
    JSON_SORT_KEYS=False,
)
# Default Flask sessions are signed (not encrypted) client-side cookies: users can READ them.
# For sensitive/revocable sessions use server-side storage (Flask-Session + Redis).
# Never app.run(debug=True) or expose the Werkzeug debugger; run under gunicorn/uvicorn behind the proxy.
Talisman(app, force_https=True, strict_transport_security=True,
         content_security_policy={...}, content_security_policy_nonce_in=['script-src'],
         frame_options='DENY', referrer_policy='strict-origin-when-cross-origin')
limiter = Limiter(get_remote_address, app=app, default_limits=["200/hour"])   # + stricter on /login
```
Use `flask-wtf` CSRF (`CSRFProtect(app)`), `argon2-cffi` for passwords, SQLAlchemy bound params.

**FastAPI**
```python
app = FastAPI(docs_url=None, redoc_url=None, openapi_url=None)   # disable in prod (or protect)
app.add_middleware(TrustedHostMiddleware, allowed_hosts=["app.example.com"])
app.add_middleware(HTTPSRedirectMiddleware)                      # if TLS terminates at the app
app.add_middleware(CORSMiddleware, allow_origins=["https://app.example.com"],
                   allow_credentials=True, allow_methods=["GET","POST"], allow_headers=["Content-Type","Authorization"])
class Item(BaseModel):
    model_config = ConfigDict(extra="forbid")      # reject unknown fields (mass assignment)
    name: constr(min_length=1, max_length=100)
# security-headers middleware: set the header baseline from 12 §1 on every response
# rate limiting: slowapi or edge; auth: dependency that fails closed; run uvicorn with --proxy-headers --forwarded-allow-ips=<proxy IP>
```

## 4. Java / Spring Boot (Spring Security 6.x)
```java
@Configuration @EnableMethodSecurity
class SecurityConfig {
  @Bean SecurityFilterChain chain(HttpSecurity http) throws Exception {
    http
      .authorizeHttpRequests(a -> a
        .requestMatchers("/public/**", "/login", "/error").permitAll()
        .requestMatchers("/admin/**").hasRole("ADMIN")
        .anyRequest().authenticated())                       // default deny
      .csrf(Customizer.withDefaults())                       // keep ON for cookie-auth apps
      .headers(h -> h
        .contentSecurityPolicy(c -> c.policyDirectives(
          "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'"))
        .httpStrictTransportSecurity(s -> s.includeSubDomains(true).maxAgeInSeconds(63072000).preload(true))
        .frameOptions(f -> f.deny())
        .referrerPolicy(r -> r.policy(ReferrerPolicyHeaderWriter.ReferrerPolicy.STRICT_ORIGIN_WHEN_CROSS_ORIGIN))
        .permissionsPolicyHeader(p -> p.policy("geolocation=(), camera=(), microphone=()")))
      .sessionManagement(s -> s.sessionFixation(f -> f.changeSessionId())
                               .maximumSessions(5))
      .requiresChannel(r -> r.anyRequest().requiresSecure());
    return http.build();
  }
  @Bean PasswordEncoder encoder() { return PasswordEncoderFactories.createDelegatingPasswordEncoder(); } // bcrypt default; Argon2PasswordEncoder needs BouncyCastle
}
```
`application.yml`:
```yaml
server:
  servlet.session:
    timeout: 30m
    cookie: { http-only: true, secure: true, same-site: lax, name: SESSION }
  error: { include-stacktrace: never, include-message: never, include-binding-errors: never }
  max-http-request-header-size: 16KB
  tomcat: { max-swallow-size: 2MB }
  forward-headers-strategy: native        # only behind a trusted proxy
spring:
  servlet.multipart: { max-file-size: 5MB, max-request-size: 10MB }
  jackson.deserialization.fail-on-unknown-properties: true
  devtools.restart.enabled: false
management:
  endpoints.web.exposure.include: health  # nothing else public; bind actuator to a private port
  endpoint.health.show-details: never
```
Use `@PreAuthorize`/method security for object-level checks; `NamedParameterJdbcTemplate`/JPA params; never `@RequestBody` entities directly (use DTOs); disable XML external entities in any custom parser; keep Spring/Tomcat patched.

## 5. .NET / ASP.NET Core 10 — HamKara

### Composition and contract

- HamKara.WebApi is the single executable host. Check `Program.cs`, `DependencyInjection.cs` and `HttpPipeline.cs` before changing Kestrel or middleware. Preserve the task-completion command path, controller routing, and the layer-specific `AGENT.md` rules.
- Check the [security baseline](../../../../docs/security/SECURITY.md) before choosing settings. At the time of adaptation, the only controller route is `GET /health/ready`. Keep the readiness response contract and restrict probe access at the deployment boundary. HSTS is enabled outside Development and Swagger is Development-only. Authentication, domain authorization, production ingress settings, and rate-limiter policies are pending.
- Serve the UI and API from the same HTTPS scheme, host, and port. The host registers no CORS policy and does not consume `Cors:AllowedOrigins`. If an actual browser client needs cross-origin access, scope its policy to required routes, exact HTTPS origins, required methods and headers, and the approved credential model. Verify both allowed and unlisted origins.
- Use the existing HTTP error contract in the WebApi layer guidance. Add framework error middleware only within the approved contract and verify the production response content. Keep HTML-only browser policies, such as CSP, tied to the component that renders pages.

### Transport and workload

- In a proxy deployment, accept forwarding only from verified `KnownProxies` or narrow `KnownIPNetworks` and cap `ForwardLimit` at the trusted hop count. Process trusted forwarding before components that use scheme, host, or client address. Configure explicit hosts at ingress and the app. Block direct backend access. In a direct deployment, own TLS at Kestrel. Confirm certificates and the HTTPS policy at the intended boundary.
- Stage HSTS after HTTPS is stable. Use subdomains and preload only when all relevant names are ready. Confirm proxy and app both accept legitimate payloads and reject requests above their budgets.
- Set Kestrel limits and matching ingress limits from the service contract and traffic evidence. For a small JSON endpoint, staging candidates are 256 KiB body, 32 KiB total headers, 64 headers, and 10 seconds for request headers. Set JSON depth, page size, query time, and cancellation separately. Keep file or batch exceptions bounded and scoped.
- When a rate limiter is needed, use ingress budgets for anonymous traffic and route policies for costly or identity-sensitive work. Place endpoint-aware limiting after routing and subject-aware limiting after authentication. Verify 429 behavior and validate a shared quota design before promising a limit across replicas.

### Identity, data, and secrets

- Select identity with the application's requirements. A bearer design verifies issuer, audience, signing key and lifetime through an approved handler. A cookie design uses Secure, HttpOnly, scoped cookies, antiforgery on state changes, and protected shared Data Protection keys if replicated. Check the existing package inventory before proposing dependencies.
- Derive the actor from validated identity. Check function, resource and field permissions before reading or changing data. For calendar updates, use current coverage and the full day delta. Use typed DTOs, service-owned invariants, EF Core projections and parameterized LINQ/SQL. Use explicit mappings for query identifiers. Verify all-or-nothing behavior and concurrency when the approved persistence design supplies it.
- PostgreSQL 17 uses Npgsql 10 and an app-owned shared `NpgsqlDataSource` for application data and logging. The current binder reads `Database:Host`, `Port`, `Name`, `User`, and `Password`. A new TLS config key requires binding before it has effect. For a production PostgreSQL TLS profile, design and verify `SslMode.VerifyFull`, the intended server name and CA, private DB reachability, and separate schema/runtime privileges. Preserve the current lifecycle and check actual log INSERT permissions.
- Keep sensitive values out of errors, logs, and validation output. Resolve secrets in deployment configuration and use synthetic values for local tests. Verify each change through the normal controller or the actual deployment boundary and record settings that remain unverified.

References: [ASP.NET Core proxy configuration](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0), [ASP.NET Core CORS](https://learn.microsoft.com/en-us/aspnet/core/security/cors?view=aspnetcore-10.0), [Npgsql transport security](https://www.npgsql.org/doc/security).

## 6. PHP / Laravel
`.env` (outside web root, not committed): `APP_ENV=production`, `APP_DEBUG=false`, `SESSION_DRIVER=redis`, `SESSION_SECURE_COOKIE=true`, `SESSION_HTTP_ONLY=true`, `SESSION_SAME_SITE=lax`, `SESSION_LIFETIME=30`. `config/hashing.php`: `'driver' => 'argon2id'`.
- Web root = `public/` only; deny dotfiles/`storage`/`vendor` at server; `php artisan config:cache`.
- Blade `{{ }}` escapes; `{!! !!}` only for sanitized content. Models: define `$fillable`; never `$guarded = []`. Eloquent/Query Builder bind params — avoid `DB::raw` with input.
- CSRF middleware on; `throttle` middleware on auth routes; `Gate`/`Policy` for authorization on every controller action.
- `php.ini`: see `11` §4 PHP hardening list (`display_errors=Off`, `expose_php=Off`, `allow_url_include=Off`, `disable_functions=…`, session cookie flags, `open_basedir`).
- Keep PHP-FPM sockets private, run as dedicated user, disable `phpinfo` pages.

## 7. Ruby on Rails
```ruby
# config/environments/production.rb
config.force_ssl = true
config.consider_all_requests_local = false
config.hosts << "app.example.com"
config.session_store :cookie_store, key: "__Host-_app_session", secure: true, httponly: true, same_site: :lax, expire_after: 30.minutes
config.filter_parameters += [:password, :token, :secret, :authorization]
# config/initializers/content_security_policy.rb: strict policy with nonce generator (see 12 §2)
# ApplicationController: protect_from_forgery with: :exception ; strong parameters (params.require().permit()), never permit!
# has_secure_password (bcrypt, raise BCrypt cost >= 12 in production) ; authorize every action (Pundit/CanCanCan) with verify_authorized
```
Use `where(name: x)`/placeholders, `sanitize_sql_like`; avoid `html_safe`/`raw` on input, `constantize`/`send` with input, `YAML.load` (use `safe_load`), `Kernel#open` with input. Run Brakeman and `bundler-audit` in CI.

## 8. Cross-framework must-haves
1. HTTPS + HSTS; secure cookie flags; `__Host-` prefixed session/CSRF cookies.
2. CSRF protection on, never globally disabled.
3. Default-deny authorization; route inventory test.
4. Argon2id/bcrypt; rate limit auth endpoints; generic auth errors; MFA.
5. Parameterized data access only; DTO allow-lists.
6. Debug off; generic errors; no stack traces; actuator/admin/docs locked.
7. Body/header/upload limits; timeouts.
8. Secrets from env/secret manager; secret scanning.
9. Structured security logging; correlation IDs; alerts.
10. Dependency lockfile + SCA + SAST in CI.
