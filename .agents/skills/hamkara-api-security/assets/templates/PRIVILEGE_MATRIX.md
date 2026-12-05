# Privilege Matrix — <project>
Rows = function/resource. Columns = roles. Cell = allowed actions (C/R/U/D/X or `—`). Anything not listed is **denied**.
Fill one table per tier; tests are generated from this.

## Application layer
| Function / resource | Anonymous | User (own) | User (others' objects) | Support | Admin | Notes / ownership rule |
|---|---|---|---|---|---|---|
| Login / register | X | — | — | — | — | |
| View own profile | — | R | — | R(audit) | R | `WHERE id = session.user_id` |
| Update own profile | — | U | — | — | U | field allow-list |
| Orders | — | CRU(own) | — | R | CRUD | tenant + owner scoped |
| Admin console | — | — | — | — | X | VPN + MFA |

## Database layer
| DB account | Used by | Privileges | Notes |
|---|---|---|---|
| app_rw | API runtime | CRUD on app.* | no DDL, no superuser, RLS enforced |
| app_ro | reporting/read paths | SELECT on app.* | |
| app_migrator | CI/deploy only | DDL | not available to runtime |

## OS / network layer
| Component | OS user | FS access | Network egress | Inbound |
|---|---|---|---|---|
| web/proxy | | | | 443 |
| app | | | | proxy only |
| db | | | none | app subnet only |
