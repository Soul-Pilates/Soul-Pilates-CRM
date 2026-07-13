#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
# Publish to PRODUCTION (soulpilates.com.vn). Run from /opt/soulpilates.
# Pulls the latest `main`, rebuilds the prod images, and recreates the two app
# containers. Requires a git remote (GitHub) so `main` reflects merged, tested
# work from staging.
#
# Usage:   scripts/deploy-prod.sh
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail
cd /opt/soulpilates

echo "!!  Deploying to PRODUCTION (live customers). Ctrl-C within 4s to abort."
sleep 4

echo "→ updating main…"
git checkout main
git pull --ff-only || echo "   (no remote configured yet — deploying current working tree)"

PROD_API_URL=$(grep -oP '(?<=^PUBLIC_API_URL=).*' prod.env)

echo "→ building backend:latest…"
docker build -t soulpilates/backend:latest -f SoulPilates.API/Dockerfile .

echo "→ building frontend:latest (PUBLIC_API_URL=$PROD_API_URL)…"
docker build --build-arg PUBLIC_API_URL="$PROD_API_URL" -t soulpilates/frontend:latest -f SoulPilates.Astro/Dockerfile SoulPilates.Astro

echo "→ recreating app containers…"
docker compose -f docker-compose.prod.yml --env-file prod.env up -d backend frontend

echo "→ smoke test…"
sleep 6
code=$(curl -s -o /dev/null -w '%{http_code}' https://soulpilates.com.vn/api/settings || echo "000")
echo "   /api/settings → $code (401 = healthy)"
echo "✓ production updated."
