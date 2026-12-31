# Soul Pilates — Production Deploy Runbook

> *Bismillah ar-Rahman ar-Raheem.*

## 1. Architecture at a glance

Host Nginx terminates HTTPS for `soulpilates.com.vn`. Docker publishes the application and data services on loopback. The public website and CRM share a backend. Use [a separate staging checkout](../STAGING-SETUP.md) for testing.

## 2. Prerequisites

- Linux, Bash, Git with `switch`, curl, Docker Engine and Compose v2.
- Host Nginx with HTTP/2 and support for `http2 on`, Certbot and DNS for the apex and www domains.
- Access to the Git origin and container registries. Run Docker as the deployment user.

## 3. Port map

| Service | Container | Host (127.0.0.1) | Nginx path |
|---|---:|---:|---|
| frontend | 80 | 3719 | `/` |
| backend | 8080 | 8391 | `/api/`, `/hubs/` |
| RustFS S3 | 9000 | 6324 | `/soulpilates-public/` |
| RustFS console | 9001 | 6325 | none |
| MongoDB | 27017 | 27117 | none |
| Redis | 6379 | 6479 | none |

MongoDB and Redis ports are defaults. Check overrides in `prod.env`.

## 4. First-time deploy

```bash
# 4.1 Clone the repo to a stable path (e.g. /opt/soulpilates)
sudo mkdir -p /opt/soulpilates && sudo chown $USER:$USER /opt/soulpilates
cd /opt/soulpilates
git clone --branch main <repo-url> .

# 4.2 Prepare env file (NEVER commit this)
cp prod.env.sample prod.env
chmod 600 prod.env
nano prod.env  # fill in every change-me-* value
```

Required substitutions:
- `MONGO_PASSWORD`, `REDIS_PASSWORD` — strong random strings.
- `JWT_SECRET` — `openssl rand -base64 64` is your friend.
- `RUSTFS_ACCESS_KEY`, `RUSTFS_SECRET_KEY` — strong random strings.
- `ADMIN_SEED_PASSWORD` — strong; you'll log in with this exactly once and immediately change it.
- Check payment settings in the CRM before accepting online orders (§7).

```bash
# 4.3 Start dependencies once. The release script only recreates app containers.
docker compose -f docker-compose.prod.yml --env-file prod.env config -q
docker compose -f docker-compose.prod.yml --env-file prod.env up -d mongo redis rustfs-bucket-init
# Install the HTTPS vhost per §5 before the first release smoke test.
scripts/deploy-prod.sh

# 4.4 Tail logs to confirm clean boot
docker compose -f docker-compose.prod.yml --env-file prod.env logs -f backend
```

Expected log line: `Now listening on: http://[::]:8080`. Followed by an `AdminSeederHostedService` message saying either "Admin already exists" or "Admin seeded".

---

## 5. Host Nginx

Follow [the Nginx installation and rollback guide](nginx/README.md). The app scripts leave host configuration and certificates untouched.

## 6. RustFS bucket bootstrap

Compose runs `rustfs-bucket-init` after RustFS becomes healthy. It creates `soulpilates-public` and grants anonymous object downloads. Verify the job exited successfully and compare a known object through both paths.

```bash
docker compose -f docker-compose.prod.yml --env-file prod.env logs rustfs-bucket-init
curl -I http://127.0.0.1:6324/soulpilates-public/example.jpg
curl -I https://soulpilates.com.vn/soulpilates-public/example.jpg
```

## 7. Payment configuration and legacy containers

Follow the [SePay deployment guide](SEPAY.md) for new VietQR orders. Preserve encrypted payOS credentials and the old webhook until all historical orders have been reconciled. For outstanding Stripe sessions, keep the signing secret available in CRM settings and retain the existing `/api/payment/webhook` endpoint. The current backend reads the signing secret even when new Stripe payments are disabled.

Older containers may still list `StripeSettings__*` and `SmtpSettings__EmailRegisterVerificationEnabled`. This version ignores them. Registration verification uses `GlobalSettings.EnableSignUpEmailVerification` in the CRM. Keep the old deployment configuration available for rollback until you have verified the running image and reconciled pending transactions.

When comparing a running container with Compose, compare the backend service's environment keys after interpolation. The static frontend receives `PUBLIC_API_URL` at build time. Redis receives its password through the command line. An external mail server has its own settings. Only the SMTP client settings belong in the CRM backend.

---

## 8. Sanity checks

```bash
# 8.1 Frontend is up
curl -I https://soulpilates.com.vn/                       # 200 + text/html
curl -I https://soulpilates.com.vn/booking                # 200 + text/html

# 8.2 API is up + CORS allowlist works
curl -i -X OPTIONS https://soulpilates.com.vn/api/auth/me \
     -H "Origin: https://soulpilates.com.vn" \
     -H "Access-Control-Request-Method: GET"
# expect 204 with Access-Control-Allow-Origin: https://soulpilates.com.vn

# 8.3 RustFS public path works
curl -I https://soulpilates.com.vn/soulpilates-public/anything
# expect 404 NoSuchKey from RustFS (proves the proxy works)

# 8.4 Verify loopback bindings for MongoDB and Redis
docker port soulpilates-prod-mongo
docker port soulpilates-prod-redis
```

If `GET /api/settings` returns Astro HTML instead of HTTP 401 without credentials, inspect the HTTPS server and its `/api/` location using `sudo nginx -T`.

## 9. First admin login & password change

1. Open `https://soulpilates.com.vn/admin/login`.
2. Sign in with `ADMIN_SEED_EMAIL` / `ADMIN_SEED_PASSWORD`.
3. **Immediately** change the password from the admin profile page.
4. Optional: rotate `ADMIN_SEED_PASSWORD` in `prod.env` to a fresh value (the seeder only runs if no admin exists, so this is just hygiene).

---

## 10. Update procedure

Before merging deployment changes, run `deploy/test-release.sh` (Compose validation and simulated releases) and `deploy/nginx/test.sh` (isolated syntax check). Use the unquoted PUBLIC_API_URL from each sample file. Frontend builds reject an origin from the wrong environment.

```bash
cd /opt/soulpilates
scripts/deploy-prod.sh
```

For the optional registry rollout, follow [GHCR deployment and rollback](GITHUB-ACTIONS.md). After cutover, use `scripts/deploy-prod.sh --ghcr` for both apps and avoid base-only Compose updates.

Release the payment migration as a pair (§7). The local default updates both apps. Use `scripts/deploy-prod.sh backend` or `scripts/deploy-prod.sh frontend` only for compatible independent changes. The old direct working-tree deploy command has been retired.

The checkout must be clean and able to fast-forward to origin/main. The script rebuilds the selected images, recreates those containers without dependencies, then checks HTTPS (anonymous API 401, website 200). Schedule downtime for replacement. A failed check exits nonzero without rolling back. Inspect `docker compose -f docker-compose.prod.yml --env-file prod.env logs --tail=100 backend frontend` and the Nginx error log. For a code rollback, release a reviewed revert on main after checking data compatibility.

## 11. Backups (Mongo + RustFS)

> [!IMPORTANT]
> Backups are **fully automated** via `deploy/backup/install.sh`. This section replaces the manual cron snippet that lived here before P4-S11. The legacy `mongodump` snippet still works as a stopgap, but the automated pipeline is what we expect to run in production.

### 11.1 Architecture

```
   prod host  ────────────────────────────────────────────────────────────────
   ┌──────────┐    ┌─────────┐    ┌─────────┐    ┌──────────────────────────┐
   │ mongo:8  │──▶│mongodump│──▶│  age -r │──▶│ b2 upload                │
   └──────────┘    └─────────┘    └─────────┘    │   mongo/YYYY/MM/DD/…age   │
                                                  └───────────┬──────────────┘
   ┌──────────┐                       ┌─────────┐             │
   │  rustfs  │──/data/rustfs/──▶│ rclone  │──▶│ b2:soulpilates-backups/  │
   └──────────┘                       │  sync   │             │  rustfs/   │
                                       └─────────┘             └────────────┘
                                                                       │
                                                  ┌──────────────────────▼─┐
                                                  │ Object Lock (30d)      │
                                                  │ compliance retention   │
                                                  └────────────────────────┘
```

- **Nightly run** at `02:00 ICT` (`19:00 UTC`) executes `run-nightly.sh`:
  1. Streams `mongodump --archive --gzip` through `age -r ${AGE_RECIPIENT}` straight to B2 as `mongo/YYYY/MM/DD/mongo-<ISO8601>.archive.gz.age` — no plaintext ever hits the host disk.
  2. `rclone sync /opt/soulpilates/data/rustfs/ → b2:${B2_BUCKET}/rustfs/` (delta-aware; only changed RustFS objects upload).
  3. Uploads a `manifests/YYYY/MM/DD/manifest-<ts>.json` describing the run — and overwrites `manifests/latest.json` for fast "latest good" lookup.
  4. Runs `prune.sh` to enforce **14 daily / 8 weekly / 12 monthly** retention.
  5. POSTs `{event: "backup_success", …}` to `BACKUP_ALERT_WEBHOOK_URL` if set.
- **Weekly restore drill** at `03:00 Sunday ICT` (`20:00 Saturday UTC`) executes `drill-restore.sh`:
  1. Downloads the manifest, fetches the latest archive, verifies `sha256`, decrypts via `age -d -i ${AGE_KEY_FILE}`.
  2. Spins up an ephemeral `mongo:8` container on `127.0.0.1:27018` (isolated from the production stack).
  3. Restores the archive and asserts non-trivial document counts in `users`, `invoices`, `clientPackages`, `ownerDistributions`, `merchandiseSkus` (the Phase 1/2/3 anchor collections).
  4. Tears the container down.
  5. POSTs `DRILL_OK` or `DRILL_FAIL` to the webhook.

> [!CAUTION]
> The `age` private key file (`AGE_KEY_FILE`) is **the only thing standing between you and an unrecoverable backup**. Print it once, store the printed copy in the studio safe, and treat it the way you'd treat the studio's bank PINs. If the host disk dies and the offline copy is lost, every backup in B2 is opaque ciphertext forever.

### 11.2 Initial Setup (day-zero)

**Owner steps in the Backblaze console:**

1. Create a private bucket named `soulpilates-backups`.
2. Enable **Object Lock** in **compliance** mode with a default retention of **30 days**. This is the ransomware mitigation — a compromised host cannot delete archives less than 30 days old.
3. Create an **Application Key** scoped to *just* the `soulpilates-backups` bucket (`Read and Write` capability). Capture the `keyID` and `applicationKey` values — they are shown only once.

**Operator steps on the prod host:**

```bash
# 1. Generate an age keypair (skip if you already have one stored offline).
sudo mkdir -p /root/.age
sudo age-keygen -o /root/.age/soulpilates.key
sudo chmod 600 /root/.age/soulpilates.key

# 2. Print the private key file and place the printout in the studio safe.
sudo cat /root/.age/soulpilates.key   # contains "# public key: age1..." + the private key

# 3. Fill the new keys in prod.env (see prod.env.sample for shapes):
sudo nano /opt/soulpilates/prod.env
#   B2_ACCOUNT_ID=…              (keyID from step 3 above)
#   B2_APPLICATION_KEY=…         (applicationKey)
#   B2_BUCKET=soulpilates-backups
#   AGE_RECIPIENT=age1…          (the public key line from /root/.age/soulpilates.key)
#   AGE_KEY_FILE=/root/.age/soulpilates.key
#   BACKUP_ALERT_WEBHOOK_URL=    (optional — Discord/Slack inbound hook)

# 4. Install the required CLIs (one-time):
sudo apt-get update
sudo apt-get install -y rclone age jq curl openssl
sudo pip3 install b2

# 5. Run the installer (idempotent — safe to re-run after every git pull):
sudo bash /opt/soulpilates/deploy/backup/install.sh

# 6. Force a backup right now and verify B2 received it:
sudo /opt/soulpilates/deploy/backup/run-nightly.sh
b2 ls --recursive soulpilates-backups mongo/ | tail

# 7. Force a restore drill and verify it lands DRILL_OK:
sudo /opt/soulpilates/deploy/backup/drill-restore.sh
```

The cron entries land in `/etc/cron.d/soulpilates-backup` and the logs in `/var/log/soulpilates/`.

### 11.3 Restoring

There are **three** restore paths. Pick by what you're doing:

#### 11.3.1 Triage — "I just want to peek at last night's backup"

```bash
sudo /opt/soulpilates/deploy/backup/restore-into-sacrificial.sh
# → prints a mongosh connection string for 127.0.0.1:27018
# → mongosh "mongodb://drill:<printed-password>@127.0.0.1:27018/?authSource=admin"
# → when done: docker rm -f soulpilates-restore-sacrificial
```

This **does not touch live data**. The sacrificial container is isolated from the production stack and bound only to localhost.

#### 11.3.2 Verification — "Is my backup pipeline actually working?"

```bash
sudo /opt/soulpilates/deploy/backup/drill-restore.sh
```

Spins up a sacrificial mongo, restores the latest archive, asserts non-trivial document counts, tears down. Webhook receives `DRILL_OK` or `DRILL_FAIL`. The weekly cron does this automatically on Sundays.

#### 11.3.3 Disaster recovery — "Mongo data is gone or corrupt"

> [!WARNING]
> This **overwrites the live `soulpilates` database**. Everything in Mongo will be replaced by the archive's contents. This is a one-way operation.

```bash
# Restore the most recent archive (typed-confirmation prompt):
sudo /opt/soulpilates/deploy/backup/restore-from-disaster.sh --latest

# Or a specific archive key (from `b2 ls --recursive soulpilates-backups mongo/`):
sudo /opt/soulpilates/deploy/backup/restore-from-disaster.sh \
  --archive-key "mongo/2026/05/11/mongo-2026-05-11T19-00-00Z.archive.gz.age"
```

The script will print:

```
 Type 'I UNDERSTAND' to continue:
```

After the restore completes:

1. **Restart the backend** so any in-memory caches reset:
   ```bash
   docker compose -f /opt/soulpilates/docker-compose.prod.yml --env-file /opt/soulpilates/prod.env restart backend
   ```
2. **Sanity-check** via the admin UI: log in, open the most recent invoice, confirm it reads.
3. **If RustFS objects were also lost** (e.g. the entire `data/rustfs/` directory is gone), restore them with:
   ```bash
   sudo rclone sync b2:soulpilates-backups/rustfs/ /opt/soulpilates/data/rustfs/
   sudo chown -R 10001:10001 /opt/soulpilates/data/rustfs
   sudo docker compose -f /opt/soulpilates/docker-compose.prod.yml --env-file /opt/soulpilates/prod.env restart rustfs
   ```

### 11.4 Troubleshooting

| Symptom                                              | Likely cause                                                         | Fix                                                                                                                                            |
|------------------------------------------------------|----------------------------------------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------|
| `run-nightly.sh` exits non-zero, webhook fires       | mongo container down / wrong creds / B2 outage                       | Tail `/var/log/soulpilates/run-nightly-<ts>.log`; verify `docker compose ps` shows mongo healthy; re-run `b2 authorize-account` manually.      |
| `prune.sh` reports many `lock-retained` entries      | Working as designed — Object Lock is preserving recent archives      | Wait until the 30d retention elapses; pruning catches up automatically. Do **not** disable Object Lock to "fix" this.                          |
| `drill-restore.sh` exits `DRILL_FAIL`                | Backup is corrupt, decryption failed, or document counts are zero    | Inspect `/var/log/soulpilates/drill-restore-<ts>.log`. If `mongorestore` succeeds but counts are zero, the live DB likely was empty when the backup was taken — check `run-nightly.sh` history. |
| `age: error: invalid recipient`                      | `AGE_RECIPIENT` in prod.env is not a valid `age1…` public key        | Re-extract the public key from `/root/.age/soulpilates.key` (`# public key: age1…`) and update prod.env.                                       |
| `b2: error: unauthorized`                            | Application key revoked or scoped to wrong bucket                    | Issue a fresh application key in the B2 console, update prod.env, re-run `install.sh`.                                                         |
| Disk fills up on prod host                           | `/var/log/soulpilates/` accumulating without rotation                | Add `/etc/logrotate.d/soulpilates` rotating `*.log` weekly (planned follow-up).                                                                |
| Restore drill mongo container conflicts on :27018    | Previous drill didn't clean up                                       | `docker rm -f soulpilates-restore-drill soulpilates-restore-sacrificial` and retry.                                                            |
| `restore-from-disaster.sh` complains "Aborted."      | Typed confirmation didn't match `I UNDERSTAND` exactly               | Re-run; it's case-sensitive on purpose.                                                                                                        |

---

## 12. Observability (Serilog + GlitchTip)

> [!IMPORTANT]
> Observability landed in P4-S10. Every API request is logged as one structured JSON line (Serilog Compact JSON) to both `docker logs` and `/var/log/soulpilates-api/api-YYYY-MM-DD.json.log`. Unhandled exceptions also flow to a **self-hosted GlitchTip instance** (Sentry-wire-compatible) running on the prod host — no data leaves the box.

### 12.1 Architecture

```
   prod host  ─────────────────────────────────────────────────────────
   ┌─────────────────────┐      ┌───────────────────┐      ┌─────────────────────┐
   │  backend         │─────▶│ console (docker)  │─────▶│ docker logs (live) │
   │  (Serilog +      │      └───────────────────┘      └─────────────────────┘
   │   Sentry SDK)    │      ┌───────────────────┐      ┌─────────────────────┐
   │                  │─────▶│ file sink (json)  │─────▶│ /var/log/...      │
   │                  │      └───────────────────┘      └─────────────────────┘
   │                  │      ┌───────────────────┐      ┌─────────────────────┐
   └────────────────────┘─────▶│ Sentry SDK over   │─────▶│ GlitchTip (web UI │
                            │  HTTP (internal)  │      │  via SSH tunnel)  │
                            └───────────────────┘      └─────────────────────┘
```

- **Serilog**: replaces ASP.NET's default console-only logger. Every event carries enrichers — `RequestId`, `UserId` (when authenticated), `Application=SoulPilates.API`, `Environment=Production`, `MachineName`, `ThreadId`. Production sinks: **Console** (Compact JSON, picked up by `docker logs`) + **File** (`/var/log/soulpilates-api/api-YYYY-MM-DD.json.log`, rolling daily, 14-day retention, 500 MB per-file cap, automatic roll-on-size).
- **Sentry SDK → GlitchTip**: every `Error`/`Fatal` log line becomes a GlitchTip Issue with the last 50 events as breadcrumbs. The SDK silently no-ops when `SENTRY_DSN` is empty, so dev environments without a GlitchTip instance just work.
- **PII scrubbing** (`SoulPilates.API/Observability/SentryScrubber.cs`): the SDK's `BeforeSend` hook replaces email/phone/JWT-shaped substrings with `[redacted-*]` before the event hits GlitchTip. **Note** — host filesystem logs are unscrubbed by design (they're the durable forensic trail and never leave the box).
- **Unhandled-exception middleware** (`SoulPilates.API/Middleware/UnhandledExceptionMiddleware.cs`): anything that escapes the per-controller try/catch blocks is logged at `Error` (→ GlitchTip Issue) and returned as RFC-7807 `ProblemDetails` with a `traceId` reference. In Production, `ex.Message` is **never** leaked to the client.

> [!CAUTION]
> GlitchTip is **internal-only**. There is no `ports:` mapping on the `glitchtip` service in `docker-compose.prod.yml`. The web UI is reached by SSH-tunneling localhost:8000 to the prod host (see §12.3). Do **not** add a port mapping or reverse-proxy entry without first wiring HTTPS + an auth gate — the GlitchTip UI is admin-level and presumes a trusted network.

### 12.2 Initial setup (day-zero)

```bash
# 1. Generate the GlitchTip secrets (one-time, save them to /opt/soulpilates/prod.env):
sudo bash -c 'openssl rand -base64 50 | tr -d "/+=" | head -c 50'   # → GLITCHTIP_SECRET_KEY
sudo bash -c 'openssl rand -base64 32 | tr -d "/+=" | head -c 32'   # → GLITCHTIP_POSTGRES_PASSWORD

# 2. Create the on-host log directory (Serilog needs to be able to write here).
sudo mkdir -p /opt/soulpilates/data/soulpilates-api-logs
sudo chmod 0755 /opt/soulpilates/data/soulpilates-api-logs

# 3. Edit prod.env — fill the four new keys (leave SENTRY_DSN blank for now):
sudo nano /opt/soulpilates/prod.env
#   GLITCHTIP_SECRET_KEY=<from step 1>
#   GLITCHTIP_POSTGRES_PASSWORD=<from step 1>
#   GLITCHTIP_DOMAIN=glitchtip.soulpilates.local
#   GLITCHTIP_EMAIL_URL=                   # leave blank for console-mailer
#   GLITCHTIP_FROM_EMAIL=glitchtip@soulpilates.com
#   SENTRY_DSN=                            # filled in step 6 below

# 4. Bring up the GlitchTip stack:
cd /opt/soulpilates
sudo docker compose -f docker-compose.prod.yml --env-file prod.env up -d \
  glitchtip-postgres glitchtip-redis glitchtip glitchtip-worker

# Verify all four are healthy:
sudo docker compose -f docker-compose.prod.yml --env-file prod.env ps glitchtip-postgres glitchtip-redis glitchtip glitchtip-worker

# 5. Create the GlitchTip superuser (interactive):
sudo docker compose -f docker-compose.prod.yml --env-file prod.env \
  exec glitchtip ./manage.py createsuperuser
# follow prompts for email + password — STORE THIS IN THE STUDIO PASSWORD MANAGER

# 6. Provision the project + DSN. From your local workstation:
#    ssh -L 8000:localhost:8000 prod-host
#    → browse to http://localhost:8000
#    → log in with the superuser from step 5
#    → Create organisation "Soul Pilates" → Create project "API" (platform: .NET)
#    → Copy the DSN shown on the project's "Client Keys" page
#    → Replace the docker network host in the DSN with `glitchtip:8000`
#      (the SDK runs INSIDE the docker network, not via the tunnel)
#      Final shape: http://<public-key>@glitchtip:8000/<project-id>

# 7. Paste the DSN into prod.env and restart the backend so the SDK picks it up:
sudo nano /opt/soulpilates/prod.env
#   SENTRY_DSN=http://...@glitchtip:8000/1
sudo docker compose -f docker-compose.prod.yml --env-file prod.env up -d --no-deps --force-recreate backend

# 8. Force a test error to verify end-to-end. Easiest is hitting a non-existent
#    endpoint that triggers an authenticated path, OR temporarily POST an empty
#    body to any controller that fails fast. Then check:
sudo tail -n 50 /opt/soulpilates/data/soulpilates-api-logs/api-$(date +%Y-%m-%d).json.log
# → should show a structured JSON line with Level=Error
# → GlitchTip web UI should show a new Issue with the stack trace + breadcrumbs
```

### 12.3 Day-to-day usage

**Inspecting structured logs on the host (no SSH tunnel needed):**

```bash
# Today's log file:
sudo tail -F /opt/soulpilates/data/soulpilates-api-logs/api-$(date +%Y-%m-%d).json.log

# Filter to errors-only with jq:
sudo cat /opt/soulpilates/data/soulpilates-api-logs/api-2026-05-12.json.log \
  | jq -c 'select(.@l=="Error" or .@l=="Fatal")'

# Find every event for a specific user:
sudo cat /opt/soulpilates/data/soulpilates-api-logs/api-2026-05-12.json.log \
  | jq -c 'select(.UserId=="662a1b3c4d5e6f7a8b9c0d1e")'

# Find every event for a specific request id (links logs across services):
sudo cat /opt/soulpilates/data/soulpilates-api-logs/api-*.json.log \
  | jq -c 'select(.RequestId=="00-abc...-xyz...-01")'
```

**Opening GlitchTip:**

```bash
# On your local workstation:
ssh -L 8000:localhost:8000 prod-host
# then browse http://localhost:8000 (keep the SSH session open)
```

GlitchTip's UI groups exceptions by stack-trace fingerprint, so the same `InvalidOperationException` thrown by 50 customers will appear as **one Issue** with a count of 50. The Issue page shows:
* Stack trace (with our codebase frames highlighted).
* Breadcrumbs — the prior ~50 log events for that request.
* Request metadata (path, method, status code).
* Tags (Environment, Release, RequestId, UserId).

**Triage workflow:**
1. Operator opens GlitchTip, sorts by "events count, descending".
2. The top Issue is what's hurting most right now. Open it, read the stack trace.
3. Click "View latest event" to see the exact breadcrumb timeline.
4. Cross-reference the `RequestId` in `/var/log/soulpilates-api/*.json.log` for the full per-request log trail (unscrubbed, includes anything we may have redacted on the way to GlitchTip).
5. Resolve in code → push deploy → mark Issue "Resolved" in GlitchTip; if it recurs, GlitchTip auto-reopens it.

### 12.4 Troubleshooting

| Symptom                                            | Likely cause                                                          | Fix                                                                                                                                                              |
|----------------------------------------------------|-----------------------------------------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Backend starts but no logs appear in the file sink | Bind-mount permission issue                                           | `sudo chmod 0755 /opt/soulpilates/data/soulpilates-api-logs` and restart the backend. Backend logs to console will show Serilog's own "failed to open" warning. |
| GlitchTip web UI never loads via SSH tunnel        | `glitchtip` container not healthy / migrations not run                | `docker compose logs glitchtip` — first boot runs Django migrations which can take 30-60s. If errors mention Postgres, check `glitchtip-postgres` is healthy.   |
| No issues appear in GlitchTip even after force-error | `SENTRY_DSN` empty or wrong host inside the DSN                     | DSN must use `glitchtip:8000` as the host (docker network) — NOT `localhost:8000` (that only works from the operator's tunnel). Update prod.env, restart backend. |
| GlitchTip issues missing breadcrumbs                | Application logs are below `Information` for `SoulPilates.*`         | Check `appsettings.Production.json` — `Serilog:MinimumLevel:Override:SoulPilates` must be `Information` or `Debug`.                                              |
| Disk fills up under `/opt/soulpilates/data/soulpilates-api-logs/` | Serilog cap not enforced (rare — misconfig) | The 500 MB per-file + 14-file cap should keep this < 7 GB. If breached, the host operator can `sudo rm` old `.json.log` files safely — they're forensic, not transactional. |
| Disk fills up under `/opt/soulpilates/data/glitchtip-postgres/` | Event retention not enforced                              | Check `GLITCHTIP_DEFAULT_EVENT_LIFETIME_DAYS=30` is set in `prod.env`. Pruning runs in `glitchtip-worker` via Celery beat.                                       |
| Production error messages contain `[redacted-*]`   | Working as designed — the SentryScrubber stripped PII                | The host-side log file is unscrubbed; cross-reference by `RequestId`/`TraceId` in `/var/log/soulpilates-api/` for the unredacted message.                       |
| Forgot the GlitchTip superuser password            | Standard Django reset path                                            | `docker compose exec glitchtip ./manage.py changepassword <email>`.                                                                                              |

---

## 13. Rotating secrets

| Secret | Effect of rotation |
|---|---|
| `JWT_SECRET` | **Graceful rotation supported (P4-S12).** Move the current value to `JWT_PREVIOUS_SECRET`, generate a fresh `JWT_SECRET` and recreate the backend after preparing the credential migration in §15.2. Existing JWTs (signed with the old key) continue to validate via the previous-key slot until they expire naturally (2h). After 2h, clear `JWT_PREVIOUS_SECRET`. See §15.2 for the step-by-step. |
| `MONGO_PASSWORD` / `REDIS_PASSWORD` | Requires updating the `mongod`/Redis side too. Easiest path: stop stack, change values in env + Mongo's user, start. |
| `RUSTFS_*` | Stop stack, change env, start. The bucket data is unaffected. |
| Legacy Stripe signing secret | Update the CRM payment settings and verify delivery (§7). |
| `ADMIN_SEED_PASSWORD` | Only matters if no admin exists in the DB. Otherwise inert. |

---

## 14. Troubleshooting

| Symptom | Likely cause | Fix |
|---|---|---|
| `502 Bad Gateway` on `/api/*` | Backend container not healthy | `docker compose ... logs backend` — fix the InvalidOperationException it almost certainly threw |
| API responds but SPA gets `CORS error` | `PUBLIC_APP_URL` doesn't match the browser's Origin | Make sure `PUBLIC_APP_URL` is `https://soulpilates.com.vn` (no trailing slash) and redeploy |
| Stripe webhook returns `503` | Signing secret missing or unreadable | See §7 |
| Stripe webhook returns `400` | Signature mismatch (wrong webhook secret) | Check the signing secret in the CRM and the unmodified request body |
| Login appears to work but every API call returns `401` | JWT secret mismatch between issuer (the running container) and validator (a stale container) | `docker compose restart backend` |
| Astro `/api/*` calls hit the 404 page instead of the backend | Nginx vhost missing the `/api/` location block | See §5 |

---

## 15. Security operations (P4-S12)

### 15.1 Rate-limit policies

Two named policies are wired in `Program.cs` via `AddRateLimiter`:

| Policy | Endpoints | Limit | Partition |
|---|---|---|---|
| `auth-login` | `POST /api/auth/login` · `POST /api/customer/login` · `GET /api/customer/verify-email` | 10 req / 60s | Per client IP |
| `auth-register` | `POST /api/customer/register` | 5 req / 60s | Per client IP |

When exceeded the API returns **HTTP 429 Too Many Requests** with a ProblemDetails body (`code = "RATE_LIMIT.EXCEEDED"`, `retryAfter` in seconds). Rate-limit hits land in the structured log at `Warning` level and become GlitchTip breadcrumbs (not Issues). To observe live:

```sh
tail -F /var/log/soulpilates-api/api-$(date +%Y-%m-%d).json.log | jq -c 'select(.MessageTemplate | test("Rate-limit hit"))'
```

**Tuning**: the per-IP partition uses `Connection.RemoteIpAddress`, which the `ForwardedHeaders` middleware (configured upstream) populates with the real upstream IP from Nginx. If you change reverse-proxy software, verify that `X-Forwarded-For` is still being honoured (a hit from `127.0.0.1` for every request is the symptom of it not being).

### 15.2 JWT key rotation

**Before rotating**, back up MongoDB and secure the current key. Arrange to re-encrypt or re-enter stored payOS and Stripe credentials and verify webhook delivery. `JWT_PREVIOUS_SECRET` validates older tokens only. It cannot decrypt stored credentials.

The API validates incoming JWTs against EITHER `JwtSettings:Secret` OR (when set) `JwtSettings:PreviousSecret`. New tokens are always signed with `Secret`. This enables a graceful overlap window so an operator-driven rotation does **not** log existing users out.

```sh
# On the prod host, in /opt/soulpilates/:
#
# 1. Copy the current JWT_SECRET into the previous-key slot.
CURRENT=$(grep '^JWT_SECRET=' prod.env | cut -d= -f2-)
sed -i "s|^JWT_PREVIOUS_SECRET=.*|JWT_PREVIOUS_SECRET=${CURRENT}|" prod.env

# 2. Generate a fresh JWT_SECRET (64 random URL-safe characters).
NEW=$(openssl rand -base64 64 | tr -d '/+=' | head -c 64)
sed -i "s|^JWT_SECRET=.*|JWT_SECRET=${NEW}|" prod.env

# 3. Recreate the backend to apply env changes. Restore and verify payment credentials.
docker compose -f docker-compose.prod.yml --env-file prod.env up -d --no-deps --force-recreate backend

# 4. (After 2 hours — the JWT lifetime — OR after manually verifying that no
#    existing sessions need the old key) clear the previous-key slot.
sed -i 's|^JWT_PREVIOUS_SECRET=.*|JWT_PREVIOUS_SECRET=|' prod.env
docker compose -f docker-compose.prod.yml --env-file prod.env up -d --no-deps --force-recreate backend
```

**Verification**: between step 3 and step 4, both the existing admin's browser session AND a newly-issued JWT should work against `GET /api/clients`. After step 4, only the newly-issued JWT.

### 15.3 CORS lockdown

`SoulPilatesCorsExtensions.AddSoulPilatesCors` enforces a boot-time guard:

- **Production** + empty `CorsSettings:AllowedOrigins` → the container exits with a clear error message. Refuses to start.
- **Development** → `AllowAnyOrigin` is permitted for the local Astro dev server's convenience.

This guard exists to prevent the operator-error case where an Astro deployment changes hostname and the operator forgets to update `CORS_ORIGINS__0`. The test that pins this behaviour is `SoulPilates.Tests/Configuration/CorsConfigurationTests.cs`.

To intentionally allow multiple Astro origins (staging + prod), use the env-indexed form:

```sh
CorsSettings__AllowedOrigins__0=https://soulpilates.com.vn
CorsSettings__AllowedOrigins__1=https://staging.soulpilates.com.vn
```

### 15.4 Vulnerability-scan cadence

Run the dependency scanners on a **quarterly** cadence (or whenever a major dependency is bumped):

```sh
# .NET side — from the repo root.
dotnet list SoulPilates.slnx package --vulnerable --include-transitive

# Frontend side.
cd SoulPilates.Astro && npm audit
```

The baseline disposition table lives in `.agent/vulnerability-scan-2026-05-11.md`. A new scan should produce its own dated file alongside, comparing against the baseline. **Gate**: any new advisory that's (a) non-transitive AND (b) high/critical AND (c) without a documented mitigation should block deployment until disposed of.

---

## 16. Out-of-scope (for now)

- **Reservation-expiry background job** — when a Stripe payment fails, we currently leave the attendance `RESERVED` indefinitely. Filed as a Phase-2 first slice.
- **Automatic production deployment** — Production remains manual. Staging supports [opt-in deployment from develop](STAGING-CD.md).
- **HA / replication** — single Mongo, single Redis; acceptable for a single-studio deployment.

---

*Alhamdulillah — Phase 4 closeout (operational-hardening trio complete).*

## Local development

Run from the repository root. If upgrading an existing local database, rename its existing local API env file to `studio.local.env` first. Keep its JWT secret and admin password. Only generate fresh credentials for a new local installation.

```sh
if [ ! -e studio.local.env ]; then
  (umask 077; printf 'JwtSettings__Secret=%s\nAdminSeed__Password=%s\n' "$(openssl rand -hex 48)" "$(openssl rand -hex 14)" > studio.local.env)
fi
docker compose -f docker-compose.local.yml up -d --build
docker compose -f docker-compose.local.yml ps
```

Open [Admin](http://localhost:4321/admin/login/) with `admin@studio.test` and the local seed password. The API listens on port 5080. This stack uses a separate MongoDB volume. For payment testing, follow [SePay Test mode on staging](SEPAY.md).
