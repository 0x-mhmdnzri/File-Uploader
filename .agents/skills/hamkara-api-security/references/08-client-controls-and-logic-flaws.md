# 08 — Client-Side Controls and Application Logic Flaws
(WAHH Ch.5 "Bypassing Client-Side Controls" → "Handling Client-Side Data Securely"; Ch.11 "Attacking Application Logic" → "Avoiding Logic Flaws")

## Contents
1. Client controls are advisory
2. Data that travels through the client
3. Opaque / signed client state
4. Browser extensions and thick clients
5. Logic flaws: the mindset
6. Classes of logic flaw and their fixes
7. Race conditions and atomicity
8. Design process to avoid logic flaws
9. Checklist

## 1. Client controls are advisory
Anything enforced in the browser — HTML `maxlength`, `disabled`/`readonly` fields, JavaScript validation, hidden form fields, dropdown choices, UI that hides buttons, obfuscated JS, compiled browser plugins — can be bypassed by sending the request directly. Treat them purely as **user experience**. Every rule must be re-enforced server-side.
Corollary: **tampering signals**. If server-side validation fails on something the UI would have blocked (value outside the dropdown, over `maxlength`, a disabled field changed, negative quantity), a real browser user didn't do that. Log it with user/IP and feed it to alerting (`09`).

## 2. Data that travels through the client
Do not use the client as storage for decisions: prices, discounts, totals, user IDs, roles, "step completed" flags, file paths, internal URLs, "isAdmin", account numbers to debit. Keep authoritative state in the **server-side session/DB** and have the client send only a reference (e.g., cart ID) from which the server recomputes everything (price lookup, totals, entitlements).
Channels to review: hidden fields, cookies, URL/query parameters, the `Referer`/`Origin` header, custom headers, local/session storage, JWT claims, ViewState-style hidden blobs, mobile app request fields.

## 3. Opaque / signed client state
When state truly must round-trip (stateless scaling, signed links, wizard state, email links):
- Use **authenticated encryption** or an **HMAC** with a server-only key; include user/session binding, purpose, and **expiry**; reject on any verification failure.
- Still validate the decoded contents like any input (a valid signature proves origin, not safety, e.g., if an older/another-user token is replayed).
- Prevent replay/swap: bind to the user, make single-use for sensitive actions.
- ASP.NET ViewState: enable MAC/encryption (default in modern versions), set `ViewStateUserKey` per user, never disable validation.
- Never use client-side "encryption" implemented in JS as a security boundary (the key is in the page).

## 4. Browser extensions and thick clients
Java applets, Flash, Silverlight, ActiveX, and compiled mobile/desktop clients can be decompiled, debugged, and have their traffic intercepted. Don't embed secrets or business rules; treat their requests as untrusted exactly like browser requests. Modern equivalents: mobile apps and SPAs — never hard-code API secrets/keys with server authority; use per-user tokens and server enforcement; certificate pinning is friction, not a control.

## 5. Logic flaws: the mindset
Logic flaws are failures of *assumptions* about how users will behave, not bugs in syntax. They are invisible to scanners and WAFs. The recurring false assumptions:
- Users will follow the intended sequence of pages.
- Users will only send the values the UI offers.
- Users will do one thing at a time.
- A function that is internal/hidden won't be called by outsiders.
- Two components that each validate "enough" together cover all cases.
- Debug/diagnostic features are harmless.
Every function needs the question: *"What if the user does this out of order, twice, at the same time, with an extreme or negative value, as another user, or with a missing/extra parameter?"*

## 6. Classes of logic flaw and their fixes
(Summarized from the book's worked examples — in the attacker's frame they are case studies; here they are test prompts for your own code.)
| Class | What goes wrong | Defense |
|---|---|---|
| **Oracle abuse** | A feature that encrypts/decrypts/signs/looks up user-chosen data can be used to craft or reveal values for other features | Separate keys/purposes per feature; authenticate-encrypt with context; never expose raw crypt/lookup primitives to users |
| **Weak identity binding in sensitive flows** | Password change/recovery trusts a client-supplied user identifier or a field that can be omitted | Derive identity from the session; require current secret; fail closed if a parameter is absent |
| **Skipped steps** | Jump straight to the final checkout/confirm URL | Server-side state machine; every step verifies prior steps |
| **Trusting client price/total/limits** | Modified amounts, discounts, quantities | Recompute server-side from IDs; ignore client totals |
| **Numeric edge cases** | Negative quantities/amounts, overflow, rounding, currency confusion, zero | Strict ranges; integer cents or `Decimal`; reject negative/zero where invalid; consistent rounding; unit tests at boundaries |
| **Business limits circumvented** | Per-transaction cap bypassed by many small or parallel transactions, or by splitting across accounts | Enforce aggregate limits per account/day/time-window server-side; velocity checks; alerts |
| **Discount/promo stacking** | Combining codes/bulk rules to reach negative or free totals | Define allowed combinations; floor totals at ≥0; one-use codes enforced atomically |
| **Escaping/sanitization interactions** | Escaping then later transformation (or un-escaping) re-creates special characters | Encode once at the final sink; avoid layered sanitize/unsanitize; reject rather than repair |
| **Validation order** | Validate before a later decode/transform changes the data | Canonicalize first; validate the form actually used |
| **Search/report/export abuse** | Features that reveal data through side channels or unfiltered queries | Apply authorization to every query; limit result counts, fields, rate |
| **Debug/diagnostic leakage** | Verbose debug output or test endpoints in production | Disable in prod; build-time removal; auth if required (`09`) |
| **Race windows** | Check-then-act gaps (login, coupons, balances, inventory) | Atomic operations, locks, unique constraints (§7) |

## 7. Race conditions and atomicity
Parallel requests can slip between a *check* and its *use* (TOCTOU): double-spend, coupon reuse, overselling, MFA/limit bypass, login state confusion from shared mutable objects across threads.
- Don't store per-request/per-user state in shared (static/global/singleton) variables; keep request-scoped state local.
- Make state transitions **atomic in the database**: single `UPDATE ... SET balance = balance - :x WHERE id=:id AND balance >= :x` and check affected rows; `SELECT ... FOR UPDATE`; serializable transactions where required; **unique constraints** for one-time actions (redeem once); optimistic locking with version columns.
- **Idempotency keys** for payment/side-effect endpoints to make retries and duplicates safe.
- Rate-limit per account and guard per-resource with mutex/locks (Redis `SET NX` w/ expiry, advisory locks).
- Make external side effects (emails, payouts) follow committed DB state (outbox pattern).
- Write concurrent tests (fire N parallel requests) for money, inventory, auth-state, and single-use token flows.

## 8. Design process to avoid logic flaws
1. **Document design assumptions** for every function (who calls it, in what order, with which value ranges, what state must hold). Review them with someone who didn't write the code.
2. Convert assumptions into **enforced invariants** (assertions, constraints, state machines, schema checks) rather than comments.
3. Review each function with an **attacker mindset** using §5's question; keep a standing "abuse case" list next to user stories.
4. Keep security-critical logic in small, reviewable, well-tested units (pricing, entitlement, state transitions, auth).
5. Treat all inter-component calls as untrusted-input boundaries; don't assume one component's validation covers another.
6. Add **business-level monitoring** (unusual refunds, many tiny transfers, rapid coupon use) — logic abuse is often detectable only there.
7. Pre-release **negative testing**: out-of-order flows, negative/huge numbers, duplicates, parallel calls, missing and extra parameters, role switching.

## 9. Checklist
- [ ] No security decision relies on HTML/JS/hidden-field/cookie data alone
- [ ] Prices/totals/entitlements recomputed server-side from references
- [ ] Multi-step flows are server-side state machines
- [ ] Money as integer minor units/`Decimal`; negative/zero/overflow tests
- [ ] Aggregate limits & velocity checks; promo rules explicit and atomic
- [ ] Atomic DB updates / unique constraints / idempotency keys for one-time & financial actions
- [ ] No debug/test endpoints in production
- [ ] Tamper-signal logging; business anomaly alerts
- [ ] Documented assumptions + abuse-case tests
