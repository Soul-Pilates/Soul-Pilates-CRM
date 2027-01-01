# Staging and release workflow

Use a dedicated checkout on the VPS for `staging.soulpilates.com.vn`. Verify that the site uses the staging API and database before writing test data.

## First deployment

Clone the same Git origin as production. Replace the repository URL and use an account with write access to the checkout.

```bash
git clone --branch develop <repo-url> /opt/soulpilates-staging
cd /opt/soulpilates-staging
cp staging.env.sample staging.env
chmod 600 staging.env
```

Follow [GHCR setup](deploy/GITHUB-ACTIONS.md) and wait for a successful develop publication before deployment. Set fresh database, Redis, RustFS, admin and JWT secrets. Use the staging domain for all public URLs. Keep email test mode enabled with a controlled inbox. Use synthetic records and leave live payment credentials out of staging. The old full restore script is disabled. For optional catalog imports see below.

```bash
scripts/deploy-staging.sh
```

The script pulls both staging images from GHCR for the same commit and starts the stack, including the RustFS bucket initializer. It checks the API and website on loopback. Configure DNS, TLS and the [staging access list](deploy/nginx/README.md) separately.

## Automatic deployment

After the first manual deployment, configure [Staging CD](deploy/STAGING-CD.md). Only pushes to develop trigger deployment. Pause it before a catalog import or feature branch test.

## Optional staging catalog import

Run from the staging checkout on the VPS with Python 3.8+, Docker and both Compose projects present. The script checks Compose labels and separate bind mounts ending in `data/mongo` and `data-staging/mongo`. It runs read queries on production using the Mongo container's existing admin credentials. Production stays online.

```bash
cd /opt/soulpilates-staging
scripts/sync-staging-catalog.sh --dry-run --days 30
```

Preview is the default. Choose 1–90 days. Imports add active public class templates, visible active packages and eligible upcoming public sessions with a matching template and instructor. Names of classes and packages and prices come from production. Verify they are suitable for testing. Instructor records are synthetic. Sessions start with zero bookings. Stable staging IDs prevent duplicates on reruns. Existing records stay unchanged, so later price changes, cancellations and deletions do not propagate. No customer, booking, payment, credential or media records are copied.

Add `--include-settings` to both preview and apply only to update `DepositPercentage` and `ReservationExpiryMinutes`. This requires one Settings document per environment. Staging payment keys and online payment switches remain unchanged.

Schedule a staging maintenance window, avoid pending payments and pause all other staging writers and deployments. Keep both Mongo containers running. Review the preview first.

```bash
docker stop soulpilates-staging-backend
scripts/sync-staging-catalog.sh --apply --days 30
```

Inspect the result before restarting. Each nonempty apply saves an undo journal in `backups/staging-catalog/<ID>.json` before writing. It contains the planned inserts and any affected settings values, not a full database snapshot. Protect these files and use only trusted local journals. Writes span multiple collections and can partially succeed. On failure inspect the error and use the printed ID to undo changes while writers remain stopped.

```bash
# Optional, newest import first. Replace BACKUP_ID with the printed ID.
scripts/sync-staging-catalog.sh --rollback BACKUP_ID
```

Rollback refuses changed imported records or affected settings, replaced containers or a restarted staging backend. Once satisfied, resume staging and check the class calendar and package list with a test account.

```bash
docker start soulpilates-staging-backend
```

Run `bash scripts/catalog/test.sh` locally with Docker and the mongo:7.0 image for an isolated integration test.

## Releases

1. Push a reviewed branch to origin and run the CRM images workflow manually for that branch. Wait for publication. In the clean staging checkout run `scripts/deploy-staging.sh feature/x` or omit the argument for `develop`.
2. Test the UI, API, media and payment flows with test data. Merge approved changes into main.
3. Follow the [production runbook](deploy/RUNBOOK.md#10-update-procedure) from /opt/soulpilates.

Keep the default distinct checkout names for Compose project isolation. Do not set a shared COMPOSE_PROJECT_NAME. Staging uses ./data-staging and production uses ./data.
