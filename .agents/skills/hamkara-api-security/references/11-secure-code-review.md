# 11 — Secure Code Review
(WAHH Ch.19 "Finding Vulnerabilities in Source Code" — methodology and "signatures" of dangerous code, used to audit **your own** code)

## Contents
1. Method
2. What to review first
3. Source → sink map by vulnerability class
4. Language/platform dangerous-API signatures
5. Configuration files to audit
6. Reviewing authentication, session, authorization
7. Comments, TODOs, dead code, hidden features
8. Reporting and fixing
9. Using scripts/scan_sinks.py

## 1. Method
White-box review is the highest-yield activity because it sees every code path, including ones black-box testing never reaches. Work in this order:
1. **Map entry points** (routes, controllers, handlers, message consumers, scheduled jobs, CLI args from untrusted sources) — `01` §4.
2. **Identify sources**: where untrusted data enters the code (request params/headers/cookies/body, uploads, DB reads of user-written data, files, env, queues, third-party responses).
3. **Identify sinks**: dangerous APIs (§3–4) — interpreters, file/OS access, outbound requests, HTML output, redirects, deserializers, crypto/random.
4. **Trace data flow** from each source toward each sink; note every validation/encoding/escaping step and whether it's correct for *that* sink and context, and whether it can be bypassed by ordering (decode after validate), type confusion (arrays/objects instead of strings), or alternate code paths.
5. **Review the security mechanisms as units**: authentication, session, authorization middleware, crypto helpers, input validators, error handlers, logging.
6. **Review config and infrastructure-as-code** (§5).
7. **Review dependencies** for known-vulnerable or abandoned packages.
Record each finding as: location, source, sink, missing/incorrect control, impact, fix, regression test.

## 2. What to review first (highest risk density)
Authentication/reset/registration; authorization middleware and any route lacking it; anything building SQL/commands/paths/HTML/XML/URLs/templates; file upload and download; outbound HTTP fetchers; deserialization and import features; admin/impersonation/debug/export features; payment and entitlement logic; cryptography and token generation; custom "security" filters and sanitizers (they're usually the buggiest).

## 3. Source → sink map by vulnerability class
| Class | Sink pattern (concept) | Safe pattern |
|---|---|---|
| SQL injection | Query string built with `+`, f-strings, `format`, `%`, template literals, string interpolation | Bound parameters / ORM query builder; allow-list identifiers |
| NoSQL injection | Request JSON/object passed directly into query filters; `$where` | Typed validation; strip `$` keys |
| OS command injection | `system`, `exec`, `popen`, backticks, `Runtime.exec`, `child_process.exec`, `subprocess(..., shell=True)` with input | Argument arrays, no shell, allow-listed args, library APIs |
| Code/expression eval | `eval`, `exec`, `Function`, `setTimeout(str)`, `ScriptEngine`, SpEL/OGNL/MVEL, `ERB.new(user)`, `render_template_string`, `Template(user).render` | Never evaluate user data; fixed templates + variables |
| Path traversal / file inclusion | File open/read/write/`sendFile`/`include`/`require` with input-derived path | ID→path map; canonical-prefix check |
| XSS | Output of input without context encoding; raw/unsafe render helpers; `innerHTML`, `document.write` | Auto-escape; `textContent`; sanitizer for rich text; CSP |
| XXE | Default-configured XML parsers on untrusted XML | Disable DTD/external entities |
| SSRF / open proxy | HTTP client call with input-derived URL/host | Allow-list, resolved-IP checks, no redirects |
| Open redirect | `redirect(request.param)`, `Location` header from input | Allow-list/relative-only |
| Header/CRLF injection | Input into response headers, cookies, mail headers, log lines | Reject CR/LF; framework APIs |
| Deserialization | `ObjectInputStream.readObject`, `BinaryFormatter`, `pickle.loads`, `yaml.load`, `unserialize`, `Marshal.load`, `node-serialize` on untrusted data | JSON + schema; signed data only |
| Weak randomness | `Math.random`, `rand`, `mt_rand`, `java.util.Random`, `random.random` for tokens/IDs/keys | CSPRNG |
| Weak crypto/hash | MD5/SHA-1/unsalted fast hash for passwords; ECB; static IV; hard-coded keys; custom crypto | Argon2id/bcrypt; AES-GCM; KMS |
| Authz gaps | Handler with no auth middleware; ID taken from request without owner check; role from request | Central policy; owner-scoped queries |
| CSRF | State-changing handler accepting cookies without token/Origin check; GET with side effects | Framework CSRF protection |
| Mass assignment | `Model(**request.json)`, `update(request.body)`, `Object.assign(model, req.body)`, `@RequestBody Entity` | DTO allow-list |
| Race/TOCTOU | Read-check-write without lock/atomic op | Atomic update, locks, unique constraints |
| Info disclosure | Exceptions/stack traces returned; debug flags; logging secrets | Generic errors; redaction |
| Insecure cookies/session | Missing `Secure/HttpOnly/SameSite`; session ID in URL; no regenerate on login | `04` |
| TLS validation off | `verify=False`, `rejectUnauthorized:false`, `InsecureSkipVerify`, trust-all managers, `CURLOPT_SSL_VERIFYPEER=0` | Proper verification |
| ReDoS | Nested quantifiers on user input | Linear-time regex / limits |

## 4. Language/platform dangerous-API signatures
Use as grep seeds; each hit is a lead to trace, not automatically a bug.

**Java (Servlet/Spring/Jakarta)**
- Sources: `request.getParameter/getHeader/getCookies/getQueryString/getInputStream/getPart`, `@RequestParam/@PathVariable/@RequestBody/@RequestHeader`, `HttpSession.getAttribute` (stored user data).
- Sinks: `Statement.execute*/createQuery("..."+)`, `EntityManager.createNativeQuery(str)`, `Runtime.exec`, `ProcessBuilder` with shell, `new File(userPath)`, `ObjectInputStream`, `XMLDecoder`, `DocumentBuilderFactory/SAXParserFactory/XMLInputFactory/TransformerFactory` (default config), `response.sendRedirect(input)`, `response.getWriter().print(input)`, JSP `<%= %>`/`${}` without `fn:escapeXml`, SpEL `parseExpression(input)`, `ScriptEngine.eval`, `URL.openConnection` with input, `Cipher.getInstance("AES")` (defaults to ECB), `java.util.Random`, `MessageDigest "MD5"/"SHA-1"` for passwords, `TrustAllCerts`/`HostnameVerifier` that returns true.
- Config: Spring `csrf().disable()`, `permitAll()` on broad matchers, actuator `management.endpoints.web.exposure.include=*`, `spring.devtools`, `server.error.include-stacktrace=always`.

**.NET (ASP.NET / Core)**
- Sources: `Request.QueryString/Form/Headers/Cookies`, model binding, `[FromBody]`, `Session[...]`.
- Sinks: `SqlCommand` with concatenated `CommandText`, `ExecuteSqlRaw`/`FromSqlRaw` with interpolation (vs `FromSqlInterpolated`), `Process.Start`, `Response.Redirect(input)`, `Html.Raw`, `@Html.Raw`, `Response.Write(input)`, `BinaryFormatter/NetDataContractSerializer/LosFormatter/ObjectStateFormatter`, `XmlDocument/XmlTextReader` with DTD processing, `File.*`/`Path.Combine(base, input)`, `Server.Transfer`, `Random` for tokens, `[ValidateInput(false)]`, `AllowHtml`, `ValidateRequest="false"`, `EnableViewStateMac=false`, `debug="true"`, `customErrors mode="Off"`, `HttpClient` w/ `ServerCertificateCustomValidationCallback => true`.

**PHP**
- Sources: `$_GET/$_POST/$_REQUEST/$_COOKIE/$_FILES/$_SERVER[...]` (headers like `HTTP_*`, `PHP_SELF`, `REQUEST_URI`), `php://input`, `$_SESSION` (stored data), `getenv`.
- Sinks: `mysql_query/mysqli_query/->query("..."."$x")`, `exec/system/passthru/shell_exec/popen/proc_open/backticks`, `eval/assert/create_function/preg_replace /e`, `include/require(_once)` with variable, `file_get_contents/fopen/readfile/file_put_contents/unlink/move_uploaded_file` with input path, `unserialize`, `extract($_GET)`, `$$var`, `header("Location: ".$x)`, `echo`/`print`/`<?= ?>` of input without `htmlspecialchars(..., ENT_QUOTES, 'UTF-8')`, `md5/sha1` for passwords, `rand/mt_rand` for tokens, `simplexml_load_string/DOMDocument::loadXML` with `LIBXML_NOENT`, `mail()` with input headers, `curl_exec` with input URL.
- php.ini hardening: `display_errors=Off`, `log_errors=On`, `expose_php=Off`, `allow_url_include=Off`, `allow_url_fopen=Off` (unless required), `open_basedir=…`, `disable_functions=exec,passthru,shell_exec,system,proc_open,popen,…`, `session.use_strict_mode=1`, `session.cookie_httponly=1`, `session.cookie_secure=1`, `session.cookie_samesite=Lax`, `session.use_only_cookies=1`, `session.use_trans_sid=0`, `file_uploads` only if needed with `upload_max_filesize` limits, `max_input_vars`, `post_max_size`. (Obsolete/removed settings the book mentions — `register_globals`, `magic_quotes`, `safe_mode` — must not be relied on; upgrade PHP.)

**Python (Django/Flask/FastAPI)**
- Sources: `request.GET/POST/args/form/json/headers/cookies/files`, path/query params in FastAPI, `request.body`.
- Sinks: `cursor.execute(f"...{x}")`/`%`-formatted SQL, `.raw()`, `.extra()`, `RawSQL`, SQLAlchemy `text(f"...")`, `os.system/popen`, `subprocess(..., shell=True)`, `eval/exec/compile`, `pickle/shelve/marshal/yaml.load` (non-safe), `open(user_path)`, `send_file/send_from_directory` with unsanitized path, `render_template_string(user)`, `mark_safe`/`|safe`/`autoescape off`, `HttpResponseRedirect(input)`, `requests.get(user_url, verify=False)`, `lxml/xml.etree` default parsers on untrusted XML (use `defusedxml`), `random` for secrets, `hashlib.md5/sha1` for passwords, `DEBUG=True`, `ALLOWED_HOSTS=['*']`, `@csrf_exempt`, `SECRET_KEY` in repo, Flask `app.run(debug=True)`, `jsonify` of raw models.

**Node.js (Express/Nest/Next)**
- Sources: `req.query/params/body/headers/cookies/files`, `location.*`/`postMessage` on the client.
- Sinks: template-literal SQL (`` `SELECT ... ${x}` ``), `child_process.exec/execSync` (shell), `eval/new Function/vm.runInNewContext`, `fs.readFile/createReadStream/res.sendFile(path.join(base,input))`, `res.redirect(req.query.x)`, `res.send(userHtml)`, `innerHTML/dangerouslySetInnerHTML/v-html`, `Object.assign/_.merge/_.defaultsDeep` with user objects (prototype pollution), `node-serialize`, `jsonwebtoken.decode` used as verify / `algorithms` unpinned, `Math.random` for tokens, `rejectUnauthorized:false`, `axios/fetch(userUrl)`, regexes with nested quantifiers, Mongo queries built from `req.body` objects, `app.use(cors())` with defaults + credentials, missing `helmet`, `X-Powered-By` enabled, `express.static` serving the project root, `trust proxy` mis-set.

**Ruby / Rails**
- Sinks: `where("... #{x}")`, `find_by_sql`, `connection.execute` with interpolation, `system/exec/%x/backticks/open("|cmd")`, `eval/instance_eval/send(user_method)/constantize(user_string)`, `render inline:`, `raw/html_safe`, `redirect_to params[:url]`, `YAML.load/Marshal.load`, `params.permit!`, `skip_before_action :verify_authenticity_token`, `Kernel#open` with input, `File.join(base, input)`.

**Go**
- Sinks: `db.Query("..."+x)`/`fmt.Sprintf` SQL, `exec.Command("sh","-c",input)`, `template.HTML(input)` / `text/template` for HTML, `filepath.Join(base,input)` without prefix check, `http.Get(userURL)`, `InsecureSkipVerify:true`, `math/rand` for secrets, `xml.Unmarshal` into types with ChainedEntity risk (less common), `http.ServeFile` with request path, unbounded `io.ReadAll(r.Body)`, missing `http.MaxBytesReader`, no server timeouts (`ReadHeaderTimeout`).

**Client-side JavaScript**
- Sources: `location.href/hash/search`, `document.referrer`, `document.cookie`, `window.name`, `postMessage` data, `localStorage`, fetched JSON.
- Sinks: `eval`, `Function`, `setTimeout/setInterval(string)`, `document.write(ln)`, `innerHTML/outerHTML/insertAdjacentHTML`, `element.src/href/action` from input, `location.assign/replace/href=`, jQuery `$()`, `.html()`, `.append(string)`.

**Database code (stored procedures/functions)**
- Dynamic SQL built inside procedures: `EXEC(@sql)`, `sp_executesql` w/o parameters, `EXECUTE IMMEDIATE`, `PREPARE ... FROM CONCAT(...)`; privileged definers (`SECURITY DEFINER`, `EXECUTE AS OWNER`); calls to OS/file features.

**Shell/CI/IaC**
- `curl | sh`, unquoted variables, `eval`, secrets echoed, `chmod 777`, `0.0.0.0/0` ingress, `*` IAM actions, privileged containers, `latest` tags, `--no-verify`.

## 5. Configuration files to audit
`web.xml/applicationContext/application.properties|yml`, `web.config`, `php.ini`, `.htaccess`, `nginx.conf`, `settings.py`, `.env*` (should not be committed), `docker-compose.yml`, `Dockerfile`, k8s manifests/Helm values, Terraform/CloudFormation, CI pipeline files, `package.json` scripts, `robots.txt`/sitemap, CORS/CSP/cookie settings, error/debug settings, default credentials, TLS settings, logging configuration.

## 6. Reviewing authentication, session, authorization
- Is every route protected by default? List routes with no authorization decorator/middleware.
- For each handler taking an ID: where is ownership checked? Is it in the same query?
- Does any code path grant access on null/empty/exception/absent parameter (fail-open)?
- Are role/permission checks done on the server from server-side data?
- Session creation: CSPRNG? regenerate on login? timeout? logout destroys server state? cookie flags?
- Password handling: algorithm, params, salt, comparison, logging, reset token generation and expiry, enumeration differences.
- MFA state tracked server-side and enforced on all protected routes?
- Impersonation/admin switches: who can invoke, audited?
- Rate limits applied on every credential-checking endpoint?

## 7. Comments, TODOs, dead code, hidden features
Search for `TODO|FIXME|HACK|XXX|temporary|backdoor|debug|test|bypass|admin|secret|password|token|key`. Comments often mark known-weak spots, disabled checks, hard-coded credentials, test accounts, and undocumented endpoints/parameters (`?debug=1`, `?admin=true`). Remove dead and test code from production builds.

## 8. Reporting and fixing
For each finding: *Class → location → data flow → why existing control fails → minimal fix (diff) → regression test → residual risk*. Fix root causes (introduce a safe helper/wrapper and ban the unsafe API with a lint rule — e.g., Semgrep/ESLint/Bandit/gosec rules) instead of patching one call-site at a time.

## 9. Using scripts/scan_sinks.py
`python scripts/scan_sinks.py <path> [--format md|json] [--min-severity low|med|high]` greps for the signatures above across common languages and prints leads with file:line, class, and fix hint. It is a **triage aid** — it has false positives and false negatives; follow with the data-flow tracing in §1. Complement with real SAST (Semgrep with `p/owasp-top-ten`, CodeQL, SonarQube, Bandit, gosec, Brakeman, `npm audit`, etc.).
