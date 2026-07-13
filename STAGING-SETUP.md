# Staging & release workflow — setup guide

This repo now supports a proper **staging → GitHub → production** flow so you
never develop directly on the live system again.

```
edit on a branch (staging dir)  →  deploy-staging + test
   →  push to GitHub  →  merge to main  →  deploy-prod
```

## What's already been set up
- **Full backup** taken before any changes → `/opt/backups/soulpilates-<timestamp>/`
  (`db-mongodump.archive.gz` + `full-soulpilates.tar.gz`, verified).
- **Git repo** initialized at `/opt/soulpilates` with a baseline commit; branches
  `main` (production) and `develop` (work). Secrets/data are gitignored.
- **Staging stack files**: `docker-compose.staging.yml`, `staging.env.sample`.
- **Scripts**: `scripts/deploy-staging.sh`, `scripts/deploy-prod.sh`,
  `scripts/sync-staging-db.sh`.

## One-time setup you need to do (needs your accounts / DNS)

### 1. Push the repo to GitHub
```bash
cd /opt/soulpilates
# create a PRIVATE repo on github.com first, then:
git remote add origin git@github.com:<you>/soulpilates-crm.git
git push -u origin main
git push origin develop
```

### 2. Create the staging working directory (separate from live)
Staging is a **second checkout** so editing/testing never touches the live source:
```bash
git clone /opt/soulpilates /opt/soulpilates-staging      # or clone from GitHub
cd /opt/soulpilates-staging
git checkout develop
cp staging.env.sample staging.env       # then fill in — see step 3
```

### 3. Fill in `staging.env` (own secrets, NOT prod's)
Generate fresh values so staging is fully isolated:
```bash
# JWT + passwords
openssl rand -hex 32          # → JWT_SECRET
openssl rand -hex 16          # → MONGO_PASSWORD / REDIS_PASSWORD / RUSTFS_SECRET_KEY
# VAPID keypair for web push (or reuse a throwaway pair)
```
Set `SMTP_TEST_REDIRECT_TO=` to your own inbox (test emails go there, never to
customers). Keep `STRIPE_ENABLED=false` unless testing payments with `sk_test_…`.

### 4. Point a staging subdomain at it (nginx + cert)
Add DNS `staging.soulpilates.com.vn` → this server, then an nginx server block
(mirror the prod one) with a TLS cert, proxying:
- `/api` and `/soulpilates-public` → the backend/rustfs (`127.0.0.1:8491`, `:6424`)
- everything else → the frontend (`127.0.0.1:3819`)

Recommended: protect the whole staging host with HTTP basic-auth so it isn't public.

### 5. Bring staging up + load data
```bash
cd /opt/soulpilates-staging
scripts/deploy-staging.sh develop     # builds :staging images, starts the stack
/opt/soulpilates/scripts/sync-staging-db.sh   # copies prod data in (PII scrubbed)
```

## Day-to-day workflow
1. In `/opt/soulpilates-staging`, branch off develop: `git checkout -b feature/x`.
2. Make changes there and `scripts/deploy-staging.sh feature/x` to test.
3. Commit + push: `git push origin feature/x`; open a PR into `main` on GitHub.
4. After review/merge, publish live: on **`/opt/soulpilates`** run
   `scripts/deploy-prod.sh` (pulls `main`, rebuilds, recreates the app containers).

> The live production dir (`/opt/soulpilates`) should only ever be updated via
> `deploy-prod.sh` (i.e. from merged `main`), not hand-edited.

## Restore from backup (if ever needed)
```bash
BK=/opt/backups/soulpilates-<timestamp>
# DB only:
docker exec -i soulpilates-prod-mongo sh -c 'mongorestore -u USER -p PASS \
  --authenticationDatabase admin --archive --gzip --drop' < "$BK/db-mongodump.archive.gz"
# Everything (code + configs + data): extract the full archive
tar xzf "$BK/full-soulpilates.tar.gz" -C /some/restore/path
```
