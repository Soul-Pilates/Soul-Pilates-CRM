#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
# Build + run the STAGING stack from the staging working dir
# (/opt/soulpilates-staging). Safe: never touches the production containers.
#
# Usage:   scripts/deploy-staging.sh [branch]     # default branch: develop
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail
cd "$(dirname "$0")/.."           # repo root of THIS (staging) checkout
BRANCH="${1:-develop}"

[ -f staging.env ] || { echo "!! staging.env missing — cp staging.env.sample staging.env and edit."; exit 1; }
STG_API_URL=$(grep -oP '(?<=^PUBLIC_API_URL=).*' staging.env)

echo "→ checking out $BRANCH…"
git fetch --all --quiet || true
git checkout "$BRANCH"
git pull --ff-only || echo "   (no remote / already up to date)"

echo "→ building backend:staging…"
docker build -t soulpilates/backend:staging -f SoulPilates.API/Dockerfile .

echo "→ building frontend:staging (PUBLIC_API_URL=$STG_API_URL)…"
docker build --build-arg PUBLIC_API_URL="$STG_API_URL" -t soulpilates/frontend:staging -f SoulPilates.Astro/Dockerfile SoulPilates.Astro

echo "→ starting staging stack…"
docker compose -f docker-compose.staging.yml --env-file staging.env up -d

echo "✓ staging deployed."
echo "  backend  → 127.0.0.1:8491   frontend → 127.0.0.1:3819"
echo "  expose via nginx as https://staging.soulpilates.com.vn (see STAGING-SETUP.md)"
