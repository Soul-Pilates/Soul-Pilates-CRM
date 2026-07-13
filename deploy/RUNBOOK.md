# Soul Pilates — Production Deploy Runbook

> *Bismillah ar-Rahman ar-Raheem.*

End-to-end procedure for standing up Soul Pilates on a fresh VPS managed by **VestaCP**.
Domain: **`soulpilates.com.vn`** (single-host, path-split deployment).

---

## 1. Architecture at a glance

```
                ┌────────────────────────────────────────────────┐
                │  VestaCP nginx (manages TLS for *.soulpilates… │
                │  ┌───────────────┐  ┌───────────┐  ┌─────────┐ │
internet ──▶    │  │ /             │  │ /api/*    │  │ /sou…/* │ │
                │  └──────┬────────┘  └─────┬─────┘  └────┬────┘ │
                └─────────┼─────────────────┼──────────────┼─────┘
                          ▼                 ▼              ▼
                     host :80           host :8080     host :9000
                  (Astro static)    (.NET backend)    (RustFS S3)

   docker-compose.prod.yml services (all bind 127.0.0.1 by default):
     • frontend  (nginx + Astro static)        :80
     • backend   (.NET 10 API)                 :8080
     • rustfs    (S3-compatible object store)  :9000
     • mongo     (internal-only, no host port)
     • redis     (internal-only, no host port)
```

All public traffic enters via VestaCP, which terminates TLS and routes by path to the appropriate Docker host port. **Mongo and Redis are never exposed to the host** — they live on the internal Docker network only.

---

## 2. Prerequisites

On the VPS:

- **VestaCP** installed and reachable via `https://<server-ip>:8083`.
- **Docker** ≥ 24 + **Docker Compose v2** (`docker compose` not `docker-compose`).
- **DNS A-record** for `soulpilates.com.vn` pointing to the VPS public IP.
- A **non-root user** with passwordless `sudo` and Docker group membership.
- Outbound HTTPS to GitHub (for `git pull`) and Docker Hub (for image pulls).

---

## 3. Port map

| Service  | Container port | Host port | Public path via VestaCP            |
|----------|----------------|-----------|------------------------------------|
| frontend | 80             | 80        | `/` (default)                      |
| backend  | 8080           | 8080      | `/api/*`, `/swagger` (dev only)    |
| rustfs   | 9000           | 9000      | `/soulpilates-public/*` (read-only)|
| mongo    | 27017          | —         | (internal only)                    |
| redis    | 6379           | —         | (internal only)                    |

> [!CAUTION]
> Bind host ports to **`127.0.0.1`** in firewall rules so the public can't bypass VestaCP. The compose file already keeps Mongo/Redis off the host; for the three exposed services, configure UFW or VestaCP's firewall to deny external access to `:80`, `:8080`, `:9000` and let only VestaCP's nginx talk to them locally.

---

## 4. First-time deploy

```bash
# 4.1 Clone the repo to a stable path (e.g. /opt/soulpilates)
sudo mkdir -p /opt/soulpilates && sudo chown $USER:$USER /opt/soulpilates
cd /opt/soulpilates
git clone <repo-url> .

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
- Keep `STRIPE_ENABLED=false` for first deploy; turn it on after Stripe wiring (§7).

```bash
# 4.3 Build / pull and start
docker compose -f docker-compose.prod.yml --env-file prod.env up -d

# 4.4 Tail logs to confirm clean boot
docker compose -f docker-compose.prod.yml --env-file prod.env logs -f backend
```

Expected log line: `Now listening on: http://[::]:8080`. Followed by an `AdminSeederHostedService` message saying either "Admin already exists" or "Admin seeded".

---

## 5. VestaCP reverse-proxy configuration

Create a Web Domain in VestaCP for `soulpilates.com.vn`. Then go to **Web Domain → Advanced Options → Proxy Template** and paste a **custom proxy template** that routes by path. Below is a reference nginx snippet for VestaCP's `nginx.conf_proxy` template:

```nginx
# /api/* → backend container
location /api/ {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Host              $host;
    proxy_set_header X-Real-IP         $remote_addr;
    proxy_set_header X-Forwarded-For   $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 300s;
    # Stripe webhook callbacks: do not buffer so signature verification gets the raw body
    proxy_request_buffering off;
}

# /soulpilates-public/* → RustFS (read-only public bucket)
location /soulpilates-public/ {
    proxy_pass http://127.0.0.1:9000;
    proxy_http_version 1.1;
    proxy_set_header Host             $host;
    proxy_set_header X-Real-IP        $remote_addr;
    proxy_set_header X-Forwarded-For  $proxy_add_x_forwarded_for;
    # Aggressive caching for immutable image assets:
    expires 30d;
    add_header Cache-Control "public";
}

# Everything else → Astro static SPA
location / {
    proxy_pass http://127.0.0.1:80;
    proxy_http_version 1.1;
    proxy_set_header Host             $host;
    proxy_set_header X-Real-IP        $remote_addr;
    proxy_set_header X-Forwarded-For  $proxy_add_x_forwarded_for;
}
```

Then issue a Let's Encrypt cert via VestaCP UI (**Web Domain → SSL Support → Let's Encrypt**).

> [!TIP]
> If you change Astro routes that look like `/api/anything` (you shouldn't, but just in case), update the path-routing order accordingly — nginx matches the most-specific prefix first.

---

## 6. RustFS bucket bootstrap

Once the stack is up, create the public bucket exactly once:

```bash
# Install AWS CLI on the VPS (or use any S3 client):
sudo apt-get install -y awscli

# Configure with your RustFS keys:
aws configure --profile rustfs
# AWS Access Key:    <RUSTFS_ACCESS_KEY value>
# AWS Secret Key:    <RUSTFS_SECRET_KEY value>
# Default region:    us-east-1
# Output:            json

# Create bucket + public-read policy:
aws --endpoint-url http://127.0.0.1:9000 --profile rustfs s3 mb s3://soulpilates-public

cat > /tmp/public-read.json <<'EOF'
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Principal": "*",
    "Action": "s3:GetObject",
    "Resource": "arn:aws:s3:::soulpilates-public/*"
  }]
}
EOF

aws --endpoint-url http://127.0.0.1:9000 --profile rustfs \
    s3api put-bucket-policy --bucket soulpilates-public --policy file:///tmp/public-read.json
```

Sanity check from your laptop:

```bash
curl -I https://soulpilates.com.vn/soulpilates-public/ANYTHING
# expect 404 NoSuchKey (proves routing works; bucket is empty so far)
```

---

## 7. Stripe wiring

Once the studio's owner signs up for Stripe:

1. **Create webhook endpoint** in Stripe Dashboard → Developers → Webhooks:
   - URL: `https://soulpilates.com.vn/api/payment/webhook`
   - Events: `payment_intent.succeeded`, `payment_intent.payment_failed`, `charge.refunded`.
2. Copy the **Signing secret** (`whsec_…`) into `prod.env` as `STRIPE_WEBHOOK_SECRET`.
3. Copy the **Publishable** + **Secret** keys into `prod.env`.
4. Flip `STRIPE_ENABLED=true`.
5. Redeploy: `docker compose -f docker-compose.prod.yml --env-file prod.env up -d`.

> [!IMPORTANT]
> The backend will **refuse to start** if `STRIPE_ENABLED=true` and any of `STRIPE_SECRET_KEY` / `STRIPE_WEBHOOK_SECRET` is empty. This is the S14 fail-fast guard; treat any "InvalidOperationException: StripeSettings.Enabled is true but … is empty" startup error as a missing env var.

Send a test event from the Stripe Dashboard's webhook page and tail backend logs:

```bash
docker compose -f docker-compose.prod.yml --env-file prod.env logs -f backend | grep -i webhook
```

Expected: `Stripe event {EventId} ({EventType}) processed successfully.`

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

# 8.4 Mongo/Redis NOT exposed
nc -zv <public-ip> 27017       # expect connection refused
nc -zv <public-ip> 6379        # expect connection refused
```

> [!WARNING]
> If `curl -I https://soulpilates.com.vn/api/anything` returns the **Astro 404 page** instead of the API's 401, your VestaCP proxy ordering is wrong — the `location /api/` block must precede the catch-all `location /`.

---

## 9. First admin login & password change

1. Open `https://soulpilates.com.vn/admin/login`.
2. Sign in with `ADMIN_SEED_EMAIL` / `ADMIN_SEED_PASSWORD`.
3. **Immediately** change the password from the admin profile page.
4. Optional: rotate `ADMIN_SEED_PASSWORD` in `prod.env` to a fresh value (the seeder only runs if no admin exists, so this is just hygiene).

---

## 10. Update procedure

```bash
cd /opt/soulpilates
git pull
docker compose -f docker-compose.prod.yml --env-file prod.env pull        # if using registry images
docker compose -f docker-compose.prod.yml --env-file prod.env up -d --build  # if building locally
docker compose -f docker-compose.prod.yml --env-file prod.env logs -f backend
```

Zero-downtime deploys aren't supported by the single-instance compose. Expect a 5–10s window where new HTTP requests get a 502 from VestaCP. Schedule for low-traffic hours.

---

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
sudo docker compose -f docker-compose.prod.yml --env-file prod.env restart backend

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
| `JWT_SECRET` | **Graceful rotation supported (P4-S12).** Move the current value to `JWT_PREVIOUS_SECRET`, generate a fresh `JWT_SECRET`, `docker compose restart backend`. Existing JWTs (signed with the old key) continue to validate via the previous-key slot until they expire naturally (2h). After 2h, clear `JWT_PREVIOUS_SECRET`. See §15.2 for the step-by-step. |
| `MONGO_PASSWORD` / `REDIS_PASSWORD` | Requires updating the `mongod`/Redis side too. Easiest path: stop stack, change values in env + Mongo's user, start. |
| `RUSTFS_*` | Stop stack, change env, start. The bucket data is unaffected. |
| `STRIPE_WEBHOOK_SECRET` | Update in Stripe Dashboard, then in env, then redeploy. |
| `ADMIN_SEED_PASSWORD` | Only matters if no admin exists in the DB. Otherwise inert. |

---

## 14. Troubleshooting

| Symptom | Likely cause | Fix |
|---|---|---|
| `502 Bad Gateway` on `/api/*` | Backend container not healthy | `docker compose ... logs backend` — fix the InvalidOperationException it almost certainly threw |
| API responds but SPA gets `CORS error` | `PUBLIC_APP_URL` doesn't match the browser's Origin | Make sure `PUBLIC_APP_URL` is `https://soulpilates.com.vn` (no trailing slash) and redeploy |
| Stripe webhook returns `503` | `STRIPE_ENABLED=false` | See §7 |
| Stripe webhook returns `400` | Signature mismatch (wrong webhook secret) | Re-copy `whsec_…` from Dashboard, update env, redeploy |
| Login appears to work but every API call returns `401` | JWT secret mismatch between issuer (the running container) and validator (a stale container) | `docker compose restart backend` |
| Astro `/api/*` calls hit the 404 page instead of the backend | VestaCP proxy template missing the `/api/` location block | See §5 |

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

**Tuning**: the per-IP partition uses `Connection.RemoteIpAddress`, which the `ForwardedHeaders` middleware (configured upstream) populates with the real upstream IP from VestaCP. If you change reverse-proxy software, verify that `X-Forwarded-For` is still being honoured (a hit from `127.0.0.1` for every request is the symptom of it not being).

### 15.2 JWT key rotation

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

# 3. Restart the backend container.
docker compose -f docker-compose.prod.yml --env-file prod.env restart backend

# 4. (After 2 hours — the JWT lifetime — OR after manually verifying that no
#    existing sessions need the old key) clear the previous-key slot.
sed -i 's|^JWT_PREVIOUS_SECRET=.*|JWT_PREVIOUS_SECRET=|' prod.env
docker compose -f docker-compose.prod.yml --env-file prod.env restart backend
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
- **CI/CD pipeline** — manual `git pull` + `docker compose up -d` for now.
- **HA / replication** — single Mongo, single Redis; acceptable for a single-studio deployment.

---

*Alhamdulillah — Phase 4 closeout (operational-hardening trio complete).*
