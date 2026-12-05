# Threat Model — <project name>
Date: <YYYY-MM-DD>  Owner: <name>  Version/commit: <sha>

## 1. System summary
- Purpose:
- Stack (language/framework/versions, web server/proxy, DB, cache, queues, cloud):
- Environments & hostnames:
- Data classes handled (credentials, PII, payment, health, secrets, IP):

## 2. Assets (what an attacker wants)
| Asset | Why it matters | Where stored | Protection today |
|---|---|---|---|

## 3. Actors
| Actor | Capabilities | Trust level |
|---|---|---|
| Anonymous internet user | | none |
| Authenticated user | | low |
| Other tenant | | none toward this tenant |
| Admin/support | | high (stolen-session risk) |
| Third-party/integration | | |
| Insider / compromised dependency | | |

## 4. Entry points (every place data enters)
| ID | Entry point | Method/protocol | Auth required | Data | Trust boundary crossed |
|---|---|---|---|---|---|
| E1 | | | | | |
(Include headers, cookies, uploads, webhooks, WebSocket, queue consumers, inbound email, imports, DB-stored user data, third-party responses.)

## 5. Data-flow / trust boundaries
(Diagram or list: browser → edge → app → DB; app → third-party; app → OS; service → service.)

## 6. Threats per entry point
For each: Forge? Tamper? Replay? Disclose? Abuse at volume? Escalate?
| Entry | Threat | Class (see references) | Likelihood | Impact | Existing control | Gap | Planned control |
|---|---|---|---|---|---|---|---|

## 7. Explicit assumptions (each must be enforced or tested)
| # | Assumption | Enforced by | Test |
|---|---|---|---|

## 8. Residual risks accepted (with owner and review date)
