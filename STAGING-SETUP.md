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

Follow [GHCR setup](deploy/GITHUB-ACTIONS.md) and wait for a successful develop publication before deployment. Set fresh database, Redis, RustFS, admin and JWT secrets. Use the staging domain for all public URLs. Keep email test mode enabled with a controlled inbox. Use synthetic records and leave live payment credentials out of staging. The optional `sync-staging-db.sh` replaces staging data from production and needs a separate privacy review before use.

```bash
scripts/deploy-staging.sh
```

The script pulls both staging images from GHCR for the same commit and starts the stack, including the RustFS bucket initializer. It checks the API and website on loopback. Configure DNS, TLS and the [staging access list](deploy/nginx/README.md) separately.

## Releases

1. Push a reviewed branch to origin and run the CRM images workflow manually for that branch. Wait for publication. In the clean staging checkout run `scripts/deploy-staging.sh feature/x` or omit the argument for `develop`.
2. Test the UI, API, media and payment flows with test data. Merge approved changes into main.
3. Follow the [production runbook](deploy/RUNBOOK.md#10-update-procedure) from /opt/soulpilates.

Keep the default distinct checkout names for Compose project isolation. Do not set a shared COMPOSE_PROJECT_NAME. Staging uses ./data-staging and production uses ./data.
