#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Build & Deploy (local VPS)
#
#  Rebuilds Docker images from the source tree in /opt/soulpilates and
#  hot-swaps the running backend + frontend containers without touching
#  MongoDB, Redis, RustFS, or GlitchTip.
#
#  Usage:
#    ./scripts/deploy.sh               # rebuild both
#    ./scripts/deploy.sh backend       # rebuild + restart backend only
#    ./scripts/deploy.sh frontend      # rebuild + restart frontend only
# ─────────────────────────────────────────────────────────────────────────────

set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="$REPO_DIR/prod.env"

# ── Load prod env for PUBLIC_API_URL ─────────────────────────────────────────
if [[ -f "$ENV_FILE" ]]; then
  while IFS= read -r line; do
    # Skip blanks and comments
    [[ "$line" =~ ^\s*$ || "$line" =~ ^\s*# ]] && continue
    [[ "$line" != *=* ]] && continue
    key="${line%%=*}"
    val="${line#*=}"
    export "$key"="$val"
  done < "$ENV_FILE"
fi

PUBLIC_API_URL="${PUBLIC_API_URL:-http://localhost}"

TARGET="${1:-both}"

log() { echo -e "\033[1;36m[deploy]\033[0m $*"; }
ok()  { echo -e "\033[1;32m[deploy]\033[0m $*"; }
err() { echo -e "\033[1;31m[deploy]\033[0m $*" >&2; }

build_backend() {
  log "Building backend image (soulpilates/backend:latest)…"
  docker build \
    -t soulpilates/backend:latest \
    -f "$REPO_DIR/SoulPilates.API/Dockerfile" \
    "$REPO_DIR"
  ok "Backend image built."
}

deploy_backend() {
  log "Restarting backend container…"
  docker compose -f "$REPO_DIR/docker-compose.prod.yml" --env-file "$ENV_FILE" \
    up -d --no-deps --force-recreate backend
  ok "Backend container restarted."
}

build_frontend() {
  log "Building frontend image (soulpilates/frontend:latest) with PUBLIC_API_URL=$PUBLIC_API_URL…"
  docker build \
    --build-arg "PUBLIC_API_URL=$PUBLIC_API_URL" \
    -t soulpilates/frontend:latest \
    -f "$REPO_DIR/SoulPilates.Astro/Dockerfile" \
    "$REPO_DIR/SoulPilates.Astro"
  ok "Frontend image built."
}

deploy_frontend() {
  log "Restarting frontend container…"
  docker compose -f "$REPO_DIR/docker-compose.prod.yml" --env-file "$ENV_FILE" \
    up -d --no-deps --force-recreate frontend
  ok "Frontend container restarted."
}

case "$TARGET" in
  backend)
    build_backend
    deploy_backend
    ;;
  frontend)
    build_frontend
    deploy_frontend
    ;;
  both|"")
    build_backend
    build_frontend
    deploy_backend
    deploy_frontend
    ;;
  *)
    err "Unknown target '$TARGET'. Use: backend | frontend | both"
    exit 1
    ;;
esac

ok "Done. Running containers:"
docker ps --filter name=soulpilates-prod-backend --filter name=soulpilates-prod-frontend \
  --format "  {{.Names}}  {{.Status}}"
