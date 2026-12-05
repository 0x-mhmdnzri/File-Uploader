# 02 — Input Handling, Validation, Canonicalization, Encoding
(WAHH Ch.2 "Handling User Input", Ch.5 "Handling Client-Side Data Securely", Ch.3 encoding schemes)

## Contents
1. Approaches ranked
2. Where to validate
3. Canonicalization and multi-step pitfalls
4. Validation rules by data type
5. Output encoding by context
6. Size, rate and structure limits
7. File uploads
8. Mass assignment / over-posting
9. Checklist

## 1. Approaches ranked (best → worst)
1. **Safe handling by construction** — parameterized queries, argument-array process APIs, auto-escaping templates. Input never becomes code, so no filtering is needed. Use wherever possible.
2. **Accept known good (allow-list)** — define exactly what is valid (type, length, charset, range, enum, regex anchored `^…$`) and reject all else. Best for validation.
3. **Semantic checks** — the value is well-formed *and* allowed in context (e.g., the order ID belongs to this user, the redirect host is on the allow-list).
4. **Sanitization** (strip/escape bad characters) — brittle; use only when you must accept free-form data (e.g., rich HTML via DOMPurify) and never as the sole control.
5. **Reject known bad (block-list)** — weakest; trivially bypassed with case changes, encodings, comment/whitespace tricks, null bytes, alternate syntax. Do not rely on it. WAF signature lists fall in this class: treat as bonus, not protection.

Combine: validate shape strictly (2), authorize semantically (3), and neutralize at the sink (1).

## 2. Where to validate
- **Server-side, always.** Client-side validation is UX only; it is bypassed by any non-browser client.
- **At every trust boundary**, not just the front door: the service that receives data re-validates it. Don't assume an internal caller is benign.
- **Boundary validation vs. context encoding**: validation answers "is this acceptable input?"; encoding answers "how do I safely embed this in *this* output context?". You need both; they are different jobs. Encode at the point of output, for that exact context.
- Log validation failures on fields a normal browser UI would already have blocked — they indicate tampering (see `09`).

## 3. Canonicalization and multi-step pitfalls
Input often passes through several decode/transform steps (URL decoding by the proxy, framework decoding, your own decoding, Unicode normalization, HTML entity decoding, base64). Attackers exploit the gap between what the validator sees and what the sink receives.
- **Order**: decode → normalize/canonicalize → validate → use. Never validate then decode; never decode twice.
- Decode **once**, at a single known place. Reject input that is still encoded after decoding (double-encoding) when it makes no sense.
- Unicode: normalize (NFC/NFKC as appropriate) *before* validating; beware case-folding and homoglyphs in usernames/emails/domains.
- **Null bytes / control characters**: reject `\0`, CR, LF unless explicitly needed.
- **Recursive/one-pass sanitizers** (strip `<script>` once) are bypassed by nesting; don't use them.
- **Sequential sanitization** (escape A then strip B) can recombine into something dangerous; prefer reject over repair.
- Validate the *final form* used by the sink (resolved path, parsed URL host, parsed integer), not the raw string.
- Be consistent across tiers: the WAF, proxy, and app must parse the same way (see request smuggling in `16`).

## 4. Validation rules by data type
| Type | Rule |
|---|---|
| Integer / number | Parse with strict parser; range check; reject leading junk; use `Decimal` for money |
| Enum / mode / sort field | Map to an internal allow-list; never pass through raw (esp. column names, `ORDER BY`) |
| ID | Prefer opaque UUIDv4/ULID; still authorize ownership server-side |
| Email | Syntax check + confirm by sending a token; length ≤254; normalize case of domain |
| URL | Parse; allow-list scheme (`https`), host allow-list, no credentials in URL; see SSRF/redirect rules |
| Filename | Don't use user-supplied names on disk; generate server-side; keep display name separately |
| Dates/times | Strict ISO-8601 parser; timezone explicit |
| Free text | Max length, UTF-8 validity, strip control chars; encode on output |
| JSON/XML | Schema validate (JSON Schema/Pydantic/Zod/Joi/Bean Validation); reject unknown fields; limit depth |
| Passwords | Don't truncate, don't alter characters, allow long (≥64) and any Unicode |
| Boolean flags / roles / prices from the client | Never accept as authority; recompute server-side |

## 5. Output encoding by context
Use the template engine's **auto-escape** and never disable it. If you must hand-encode, the context decides:
| Context | Encoding |
|---|---|
| HTML body | HTML-entity encode `& < > " '` |
| HTML attribute | Encode as above **and always quote** the attribute |
| JavaScript string/data | Don't concatenate. Put data in JSON in a `data-*` attribute or a `<script type="application/json">` block (escape `<`, `>`, `&`, U+2028/2029), then `JSON.parse` |
| URL component | Percent-encode (`encodeURIComponent`) |
| CSS | Avoid user data in CSS; if needed, strict allow-list of values |
| HTTP header | Reject CR/LF; use framework header APIs |
| SQL / LDAP / XPath / shell / XML | Don't encode manually — use the parameterized/safe API (`06`) |
There is **no universal escape function**. Wrong-context encoding is a common cause of "we sanitize but still got XSS".

## 6. Size, rate and structure limits
Set explicit caps at proxy *and* app: request line/header size, header count, body size, multipart parts, JSON depth/array length, string length, query result page size, per-user/IP request rate, concurrent connections, request duration. Limits turn many DoS and parsing attacks into non-events. (Concrete values in `12`.)

## 7. File uploads
- Allow-list extensions **and** verify content (magic bytes / parse the image); don't trust `Content-Type`.
- Store outside the web root or in object storage with private ACL; random server-generated name; never execute uploaded content.
- Serve from a **separate origin/domain** (no cookies) with `Content-Disposition: attachment` where possible and `X-Content-Type-Options: nosniff`.
- Re-encode images (strip metadata/polyglots); virus-scan if relevant; cap size; rate-limit.
- Reject archives that expand beyond limits (zip bombs) and entries with `../` paths (zip-slip).
- SVG and HTML uploads are active content — block or sanitize/serve as download.

## 8. Mass assignment / over-posting
Never bind request bodies directly onto persistent models. Use explicit DTO/serializer allow-lists of writable fields; make `role`, `is_admin`, `tenant_id`, `price`, `owner_id`, `verified` etc. server-controlled.

## 9. Checklist
- [ ] Every entry point from the inventory has a defined validation rule or schema
- [ ] Validation happens server-side after canonicalization
- [ ] No block-list as primary control
- [ ] Output encoding is automatic and context-correct; auto-escape never disabled
- [ ] Limits set on sizes/depth/rate at proxy and app
- [ ] Uploads: stored privately, renamed, content-verified, served safely
- [ ] DTO allow-lists prevent mass assignment
- [ ] Validation failures on UI-prevented fields are logged and alerted
