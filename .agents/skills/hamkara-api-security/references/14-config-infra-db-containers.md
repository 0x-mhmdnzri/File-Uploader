# 14 — Config: Databases, Containers, Kubernetes, CI/CD, Secrets

> Confirm syntax against your database/orchestrator version before applying. Always apply to staging first and keep rollbacks.

## Contents
1. PostgreSQL
2. MySQL / MariaDB
3. MongoDB / Redis (brief)
4. Docker image
5. docker-compose runtime
6. Kubernetes
7. CI/CD pipeline
8. Secrets management
9. Backups

## 1. PostgreSQL
Roles (separate duties; the runtime role never owns tables, so RLS can't be bypassed by ownership):
```sql
-- run as superuser once; names are examples
CREATE ROLE app_owner  NOLOGIN;                                   -- owns schema/objects
CREATE ROLE app_migrator LOGIN PASSWORD :'migr_pw' IN ROLE app_owner;  -- used only by CI/deploy
CREATE ROLE app_rw LOGIN PASSWORD :'rw_pw' NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION CONNECTION LIMIT 50;
CREATE ROLE app_ro LOGIN PASSWORD :'ro_pw' NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION CONNECTION LIMIT 20;

REVOKE ALL ON DATABASE appdb FROM PUBLIC;
GRANT  CONNECT ON DATABASE appdb TO app_rw, app_ro, app_migrator;

\c appdb
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA app AUTHORIZATION app_owner;
GRANT USAGE ON SCHEMA app TO app_rw, app_ro;

GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA app TO app_rw;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA app TO app_rw;
GRANT SELECT ON ALL TABLES IN SCHEMA app TO app_ro;
ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA app GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app_rw;
ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA app GRANT SELECT ON TABLES TO app_ro;
ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA app GRANT USAGE, SELECT ON SEQUENCES TO app_rw;

ALTER ROLE app_rw SET search_path = app;                          -- avoid search_path hijack
ALTER ROLE app_rw SET statement_timeout = '15s';
ALTER ROLE app_rw SET idle_in_transaction_session_timeout = '30s';
```
Row-level security for multi-tenant tables:
```sql
ALTER TABLE app.invoices ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.invoices FORCE  ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON app.invoices
  USING      (tenant_id = current_setting('app.tenant_id', true)::uuid)
  WITH CHECK (tenant_id = current_setting('app.tenant_id', true)::uuid);
-- per request/transaction, in the app (parameterized):  SELECT set_config('app.tenant_id', $1, true);
-- Write a test that a session with tenant A cannot read/write tenant B rows, and that a missing setting returns zero rows.
```
Server settings (`postgresql.conf` / `pg_hba.conf`):
```
listen_addresses = '10.0.1.5'            # private interface only
ssl = on ; ssl_min_protocol_version = 'TLSv1.2'
password_encryption = scram-sha-256
log_connections = on ; log_disconnections = on ; log_min_duration_statement = 500
# pg_hba.conf — TLS + SCRAM only, from the app subnet only:
hostssl  appdb  app_rw  10.0.2.0/24  scram-sha-256
hostssl  appdb  app_ro  10.0.2.0/24  scram-sha-256
host     all    all     0.0.0.0/0    reject
```
Disable/avoid: superuser for the app, `COPY ... PROGRAM`, untrusted extensions/PLs, `trust` auth, default `postgres` password. Encrypt backups; patch minor versions.

## 2. MySQL / MariaDB
```sql
CREATE USER 'app'@'10.0.2.%' IDENTIFIED BY '...' REQUIRE SSL;
GRANT SELECT, INSERT, UPDATE, DELETE ON appdb.* TO 'app'@'10.0.2.%';   -- no FILE, SUPER, PROCESS, DDL, GRANT OPTION
DROP USER IF EXISTS ''@'localhost'; DROP DATABASE IF EXISTS test;
```
`my.cnf`: `bind-address=10.0.1.5`, `require_secure_transport=ON`, `local_infile=0`, `skip_symbolic_links=ON`, `secure_file_priv=/var/lib/mysql-files`, `skip_name_resolve=ON`, `sql_mode=STRICT_ALL_TABLES,...` (strict mode prevents silent truncation logic bugs). Separate migration user for DDL.

## 3. MongoDB / Redis (brief)
- **MongoDB**: `security.authorization: enabled`, bind to private IP, TLS on, role-based users per service, disable server-side JS (`security.javascriptEnabled: false`), no anonymous access, network-restrict.
- **Redis**: `bind 127.0.0.1` or private IP, `protected-mode yes`, `requirepass`/ACL users with command restrictions (`ACL SETUSER app on >pw ~app:* +@read +@write -@dangerous`), rename/disable `CONFIG/FLUSHALL/DEBUG/MODULE`, TLS, never expose to the internet (a very common compromise vector).
- **Elasticsearch/OpenSearch/Memcached/RabbitMQ/Kafka**: authentication on, private networks, TLS, no default creds.

## 4. Docker image
```dockerfile
# syntax=docker/dockerfile:1
FROM node:22-slim@sha256:<digest> AS build         # pin by digest; update via Renovate
WORKDIR /app
COPY package*.json ./
RUN npm ci --ignore-scripts
COPY . .
RUN npm run build && npm prune --omit=dev

FROM gcr.io/distroless/nodejs22-debian12:nonroot@sha256:<digest>   # minimal runtime, non-root
WORKDIR /app
COPY --from=build --chown=nonroot:nonroot /app/dist ./dist
COPY --from=build --chown=nonroot:nonroot /app/node_modules ./node_modules
ENV NODE_ENV=production
USER nonroot
EXPOSE 8080
CMD ["dist/server.js"]
```
`.dockerignore`: `.git`, `.env*`, `*.pem`, `*.key`, `node_modules`, `tests`, `docs`, `*.md`, `Dockerfile*`, IaC and CI files. Rules: **no secrets in layers or build args**; use BuildKit secrets (`RUN --mount=type=secret`); fixed tags/digests (never `latest`); no `sudo`, no SSH daemon; no package managers/shells in the final image where feasible; scan with Trivy/Grype; sign with cosign; rebuild on base-image updates. Python analog: `python:3.x-slim` + `pip install --no-cache-dir --require-hashes -r requirements.txt` + `USER 10001`.

## 5. docker-compose runtime
```yaml
services:
  app:
    image: registry.example.com/app@sha256:<digest>
    user: "10001:10001"
    read_only: true
    tmpfs: [ "/tmp:rw,noexec,nosuid,size=64m" ]
    cap_drop: [ ALL ]
    security_opt: [ "no-new-privileges:true" ]
    pids_limit: 256
    mem_limit: 512m
    cpus: "1.0"
    environment: { NODE_ENV: production }
    secrets: [ db_password ]            # file-mounted at /run/secrets/db_password
    networks: [ backend ]
    healthcheck: { test: ["CMD", "node", "dist/health.js"], interval: 30s, timeout: 3s, retries: 3 }
    restart: unless-stopped
  db:
    image: postgres:16@sha256:<digest>
    networks: [ backend ]               # no `ports:` — not published to host
networks:
  backend: { internal: true }          # no outbound internet for db; use a separate egress network for app if needed
secrets:
  db_password: { file: ./secrets/db_password }   # file kept out of git
```
Never mount `/var/run/docker.sock`, never `privileged: true`, never `network_mode: host`, publish only the reverse proxy's ports.

## 6. Kubernetes
```yaml
apiVersion: apps/v1
kind: Deployment
metadata: { name: app }
spec:
  replicas: 3
  selector: { matchLabels: { app: app } }
  template:
    metadata: { labels: { app: app } }
    spec:
      automountServiceAccountToken: false
      securityContext: { runAsNonRoot: true, runAsUser: 10001, fsGroup: 10001, seccompProfile: { type: RuntimeDefault } }
      containers:
      - name: app
        image: registry.example.com/app@sha256:<digest>
        securityContext: { allowPrivilegeEscalation: false, readOnlyRootFilesystem: true, capabilities: { drop: ["ALL"] } }
        resources: { requests: { cpu: 100m, memory: 128Mi }, limits: { cpu: "1", memory: 512Mi } }
        ports: [ { containerPort: 8080 } ]
        readinessProbe: { httpGet: { path: /healthz, port: 8080 } }
        volumeMounts: [ { name: tmp, mountPath: /tmp } ]
      volumes: [ { name: tmp, emptyDir: { medium: Memory, sizeLimit: 64Mi } } ]
---
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata: { name: default-deny }
spec: { podSelector: {}, policyTypes: [Ingress, Egress] }     # then add explicit allow policies (ingress from proxy, egress to DB/DNS only)
```
Also: namespace Pod Security Admission `restricted`; RBAC least privilege (no `cluster-admin` for workloads, no wildcard verbs); secrets from an external secrets operator/KMS (enable etcd encryption); admission policies (Kyverno/Gatekeeper) to enforce signed images, no `latest`, no privileged; restrict egress to block metadata endpoints; API server not public; audit logging on.

## 7. CI/CD pipeline (GitHub Actions shape — adapt to your CI)
```yaml
permissions: { contents: read }                 # default least privilege; raise per-job only
jobs:
  security:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@<full-commit-sha>        # pin third-party actions by SHA
        with: { persist-credentials: false, fetch-depth: 0 }
      - name: Secret scan        # gitleaks / trufflehog
      - name: SAST               # semgrep --config p/owasp-top-ten --error ; CodeQL
      - name: Dependency audit   # npm audit --omit=dev / pip-audit / osv-scanner / govulncheck
      - name: IaC scan           # checkov / tfsec / kube-linter / hadolint
      - name: Build image
      - name: Image scan         # trivy image --exit-code 1 --severity HIGH,CRITICAL
      - name: SBOM + sign        # syft + cosign
      - name: Unit/integration security tests (see 15)
```
Rules: protected main branch + required reviews; no secrets in logs (masking on); short-lived OIDC credentials instead of long-lived cloud keys; separate deploy credentials per environment; ephemeral runners; block `pull_request_target` misuse with untrusted code; pin tool versions; fail the build on high/critical findings with documented, time-boxed exceptions.

## 8. Secrets management
- Source of truth: Vault / AWS Secrets Manager / GCP Secret Manager / Azure Key Vault / Doppler; app fetches at start or gets injected file/env at runtime; prefer **dynamic, short-lived** DB credentials.
- Separate per environment and per service; rotation schedule (automated where possible); revoke on staff changes.
- Encrypt at rest (KMS keys, envelope encryption); audit access.
- Never commit `.env` (commit `.env.example`); never bake into images or front-end bundles (anything shipped to the browser is public).
- If a secret leaks: revoke → rotate → investigate → purge history → post-mortem.

## 9. Backups
Encrypted at rest and in transit; separate account/credentials from production (so prod compromise can't delete them); at least one **immutable/offline** copy (object lock/WORM); **restore drills** on a schedule with measured RTO/RPO; protect backup restore rights with MFA; include configs/IaC/secrets-metadata, not only data.
