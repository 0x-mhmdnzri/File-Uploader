# 06 — Injection and Back-End Components
(WAHH Ch.9 "Attacking Data Stores", Ch.10 "Attacking Back-End Components" — prevention sections; plus [MODERN] additions)

## Contents
1. The one idea behind all injection
2. SQL
3. NoSQL
4. XPath and LDAP
5. OS command and dynamic code execution
6. Path traversal and file inclusion
7. XML (XXE), SOAP
8. Back-end HTTP requests: SSRF, redirection, parameter injection
9. SMTP / email header injection
10. Template injection, deserialization, ReDoS [MODERN]
11. Database account hardening
12. Checklist

## 1. The one idea
Injection happens when **data is concatenated into an instruction** interpreted by another component. The cure is to keep them separate by construction: pass data through a channel the interpreter treats as *data only* (bind parameters, argument arrays, DOM text nodes). Escaping is a fallback; block-lists are not a defense. Apply this to **all** interpreters and to **second-order** data (values you previously stored are still untrusted when reused).

## 2. SQL
- **Parameterize every value**: prepared statements / bound parameters / ORM query builders. This applies to `INSERT/UPDATE/DELETE`, `LIKE`, `IN (...)` (generate the right number of placeholders), `LIMIT/OFFSET` (bind as integers), and values from your own DB or cache.
- **Identifiers** (table, column, sort direction) can't be bound: map user choices to an **allow-list** of known identifiers (`{"name":"name","date":"created_at"}`), never interpolate raw.
- ORMs: avoid `raw()`, `.extra()`, `text()`, string-formatted `where()`, `$queryRawUnsafe`, `Sequelize.literal`, `find_by_sql` with interpolation, `createQuery("..."+x)`. Use their parameter binding.
- Stored procedures are safe only if they don't build dynamic SQL from parameters.
- Escape `%` and `_` for `LIKE` when searching literally.
- Don't rely on type-casting alone; still bind.
- Reduce impact: least-privilege DB account (§11), no stacked queries if the driver allows disabling, generic errors (no SQL text to users), query timeouts and result caps.
- Never "fix" by stripping quotes/keywords: filters are bypassed by encoding, comments, case, and alternate syntax.

## 3. NoSQL (MongoDB and similar)
- Injection comes from **objects/operators in input** (`{"$ne": ""}`, `$where`, `$regex`). Enforce types: require strings/numbers explicitly; reject objects/arrays where scalars are expected; use schema validation (Zod/Joi/Pydantic/Mongoose strict) and strip keys starting with `$` or containing `.` (mongo-sanitize or equivalent).
- Never evaluate user data as JavaScript (`$where`, `mapReduce`, server-side JS); disable server-side JS in the DB config.
- Use the driver's typed query builders; never build query JSON via string concatenation.

## 4. XPath and LDAP
- **XPath**: use parameterized/variable-bound XPath APIs; if unavailable, strictly validate allow-listed characters and escape quotes. Prefer not to query XML with user input at all.
- **LDAP**: escape per context — **filter** values (RFC 4515: `\ * ( ) NUL`) and **DN** components (RFC 4514) with the library's escape helper; allow-list characters for usernames; bind with a low-privilege service account; never build filters by string concatenation.

## 5. OS command and dynamic code execution
- **Avoid shelling out.** Use language/library APIs (e.g., an image library instead of calling `convert`).
- If unavoidable: call the program with an **argument array** and no shell (`subprocess.run([...], shell=False)`, `execFile`/`spawn` without `shell:true`, `ProcessBuilder`, `exec.Command`), allow-list arguments (enum values, validated integers), prefix user-provided file names so they can't start with `-`, use `--` terminators, absolute binary paths, minimal environment, resource/time limits, unprivileged user, sandbox.
- **Never** pass user data to `eval`, `exec`, `Function()`, `setTimeout(string)`, `include/require` of computed paths, `Runtime.exec` with a single concatenated string, `system`, backticks, `popen`, template engines in "unsafe/raw" mode, expression languages (SpEL/OGNL/MVEL), or `pickle`/YAML unsafe loaders.
- Dynamic features that choose a class/function by name from input → allow-list mapping only.

## 6. Path traversal and file inclusion
- Best: don't put user input in file paths. Map an opaque ID → server-known path from the DB.
- If you must accept a name: canonicalize (`realpath`/`Path.resolve()`/`File.getCanonicalPath()`), then verify the result is **inside the intended base directory** (compare resolved prefix with a trailing separator); reject absolute paths, `..`, drive letters, UNC paths, null bytes, and encoded variants *after* decoding once; allow-list extension/charset.
- Run the process with filesystem permissions that deny access outside the content directories; consider chroot/containers with read-only mounts.
- **File inclusion** (PHP/others): disable remote includes (`allow_url_include=Off`, `allow_url_fopen=Off` unless needed), never include computed paths from input; select from a fixed map.
- Beware archive extraction (zip-slip), symlinks, and temp-file races (use secure temp APIs).

## 7. XML (XXE) and SOAP
- Configure **every** XML parser to disable DTDs/external entities/external schemas/XInclude (language-specific flags: e.g., `disallow-doctype-decl`, `XMLConstants.FEATURE_SECURE_PROCESSING`, `libxml_disable_entity_loader`/`LIBXML_NONET` w/o `NOENT`, `defusedxml` in Python, `.NET XmlReaderSettings.DtdProcessing = Prohibit`). Prefer JSON; if XML is required (SOAP, SAML, SVG, Office docs), use hardened parsers and validate against a schema.
- XML/SOAP **injection**: when building XML, never concatenate user data; use a DOM/serializer that escapes `< > & " '`. Validate against schema; reject unexpected elements.
- SAML: use a maintained library; validate signatures over the *correct* element (signature-wrapping defenses), audience, replay.

## 8. Back-end HTTP requests: SSRF, redirection, parameter injection
These are triggered whenever the server fetches or forwards something based on user input (URL fetchers, webhooks, image/avatar import, PDF renderers, link previews, import-from-URL, proxy endpoints, OAuth callbacks).
- **SSRF controls** [MODERN]: allow-list schemes (`https`) and destination hosts; resolve DNS yourself, check **all** resulting IPs against a deny-list (loopback, RFC1918, link-local `169.254.0.0/16` incl. cloud metadata, `::1`, ULA, multicast), then connect to the **resolved IP** (defeats DNS rebinding/TOCTOU); don't auto-follow redirects (or re-validate each hop); cap size/time; don't return raw response bodies/errors to the user. Layer **network egress rules** so the app can't reach internal admin/metadata services; enable IMDSv2/metadata hop-limit and don't expose cloud credentials to the app role beyond need.
- **Server-side redirection**: when the app passes the user's value as a URL/path to a back-end service, validate it against allowed targets so `../` or absolute URLs can't retarget the call; use IDs not URLs.
- **HTTP parameter injection/pollution**: when building a back-end query string or form body, **URL-encode each value** and build with a library (`URLSearchParams`, `requests(params=...)`); don't concatenate `&name=value`. Decide and test how duplicate parameters are handled by each tier (first/last/array) and reject duplicates where unexpected.
- Never forward user-supplied headers wholesale to back-ends; set `Host`, auth and internal headers yourself.

## 9. SMTP / email header injection
- Use a mail library with structured fields; **reject CR/LF** (and Unicode line separators) in any value used in headers (`To`, `From`, `Subject`, `Reply-To`).
- Don't let users choose arbitrary recipients/`From`; if you have a "contact" form, fix the recipient server-side and rate-limit/CAPTCHA to prevent abuse as a spam relay.
- Validate addresses; don't pass user data to `sendmail` flags or raw SMTP dialogs.
- Encode body text properly; avoid reflecting raw user HTML in HTML mail.

## 10. Template injection, deserialization, ReDoS  [MODERN]
- **SSTI**: never render user-supplied template strings; pass user data only as template *variables*; sandbox if you must offer templating (and prefer logic-less formats).
- **Insecure deserialization**: never deserialize untrusted data with native object serializers (Java `ObjectInputStream`, .NET `BinaryFormatter`, PHP `unserialize`, Python `pickle`/unsafe `yaml.load`, Ruby `Marshal`/`YAML.load`, Node `node-serialize`). Use JSON + schema; if you must, sign-then-verify with a server key *before* parsing and use allow-listed types.
- **ReDoS**: avoid catastrophic-backtracking regexes on user input; use linear-time engines (RE2) or bound input length and timeouts.
- **Prototype pollution** (JS): reject `__proto__`/`constructor`/`prototype` keys in merged objects; use `Object.create(null)`/`Map`; keep merge libs patched.
- **Header/log injection**: strip CR/LF from values written to headers and logs (`09`).

## 11. Database account hardening
- The runtime account owns **no DDL**, no `SUPERUSER`/`DBA`, no file I/O (`FILE`, `COPY ... PROGRAM`), no OS exec (`xp_cmdshell`, `UTL_FILE`), no linked-server abilities; grant only the exact table/column/CRUD it needs. Separate **migration** account used only by CI/deploy.
- Use different DB accounts for read-only paths vs. write paths where architecture allows.
- Network: DB listens on a private interface; TLS to DB; no default/guest accounts; change default creds; disable unneeded features/extensions; patch.
- Enable query timeouts, connection limits, statement logging for anomalies.
(Concrete grants: `14`.)

## 12. Checklist
- [ ] 100% of SQL values bound; identifiers via allow-list; no string-built queries (scanner + review)
- [ ] NoSQL: types enforced, `$`-operators stripped, server-side JS disabled
- [ ] LDAP/XPath: escaped/parameterized
- [ ] No shell calls; if any, argument arrays + allow-listed args
- [ ] No user data in file paths; canonical-prefix check where unavoidable
- [ ] XML parsers hardened (no DTD/external entities); XML built via serializers
- [ ] Outbound fetches: scheme/host allow-list, IP deny-list after resolution, no blind redirects, egress firewall
- [ ] Back-end params URL-encoded via libraries; CR/LF rejected in headers/mail fields
- [ ] No untrusted deserialization; no SSTI; regexes safe
- [ ] DB runtime account least-privileged; DB private & TLS
