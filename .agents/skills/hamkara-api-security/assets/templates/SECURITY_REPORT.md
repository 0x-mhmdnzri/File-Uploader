# Security Hardening Report — <project>
Date: <YYYY-MM-DD>  Scope: <repos/services/environments>  Commit: <sha>
Standards targeted: OWASP ASVS L<2|3>, <others>

## 1. Executive summary
(3–5 lines: posture before/after, top residual risks.)

## 2. Findings and changes
| ID | Severity | Class | Location (file:line / config) | Issue | Fix applied (diff/commit) | Verified by (test/command) |
|---|---|---|---|---|---|---|

## 3. Controls now in place
| Control | Where implemented | Verified by | Reference (skill file) |
|---|---|---|---|
| Parameterized queries | | | 06 |
| Argon2id password hashing | | | 03 |
| Session cookie flags & rotation | | | 04 |
| Default-deny authorization + tests | | | 05 |
| CSP / headers | | | 07, 12 |
| TLS/HSTS | | | 12 |
| Least-privilege DB/OS/container | | | 10, 14 |
| Logging/alerting | | | 09 |
| CI security gates | | | 15 |

## 4. Not verified / requires manual action by the owner
(DNS/CAA, cloud IAM, secret rotation, WAF onboarding, pen test, backups drill…)

## 5. Residual risk register
| Risk | Likelihood | Impact | Mitigation | Owner | Review date |
|---|---|---|---|---|---|

## 6. Backlog (prioritized)
1.
