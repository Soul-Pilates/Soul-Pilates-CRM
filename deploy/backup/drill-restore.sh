#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Weekly Automated Restore Drill (P4-S11)
#
#  Pulls the latest mongo archive from B2, restores into a sacrificial mongo:8
#  container (NOT the production database), runs smoke assertions, then tears
#  the container down. Reports outcome via webhook.
#
#  Mitigates risk P4-R6: backup verification often skipped until disaster.
#  Runs from host cron every Sunday 03:00 Asia/Ho_Chi_Minh (Saturday 20:00 UTC).
#
#  Bismillah.
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail

SOULPILATES_ROOT="${SOULPILATES_ROOT:-/opt/soulpilates}"
PROD_ENV_FILE="${PROD_ENV_FILE:-${SOULPILATES_ROOT}/prod.env}"
LOG_DIR="${LOG_DIR:-/var/log/soulpilates}"
mkdir -p "$LOG_DIR"

if [[ ! -r "$PROD_ENV_FILE" ]]; then
  echo "FATAL: cannot read $PROD_ENV_FILE" >&2
  exit 2
fi
set -a
# shellcheck disable=SC1090
source "$PROD_ENV_FILE"
set +a

: "${B2_ACCOUNT_ID:?}"
: "${B2_APPLICATION_KEY:?}"
: "${B2_BUCKET:?}"
: "${AGE_KEY_FILE:?AGE_KEY_FILE (path to age identity / private key) not set in prod.env}"

BACKUP_ALERT_WEBHOOK_URL="${BACKUP_ALERT_WEBHOOK_URL:-}"

TS="$(date -u +%Y-%m-%dT%H-%M-%SZ)"
LOG_FILE="${LOG_DIR}/drill-restore-${TS}.log"
START_EPOCH="$(date -u +%s)"

CONTAINER_NAME="soulpilates-restore-drill"
DRILL_PORT="${DRILL_PORT:-27018}"
DRILL_ROOT_PASSWORD="$(openssl rand -hex 16)"

DETAILS=""
STATUS="DRILL_FAIL"

log() {
  printf '[%s] %s\n' "$(date -u +%H:%M:%SZ)" "$*" | tee -a "$LOG_FILE"
}

report() {
  local end_epoch
  end_epoch="$(date -u +%s)"
  local duration=$(( end_epoch - START_EPOCH ))
  log "Final status: ${STATUS} (${duration}s)"
  if [[ -n "$BACKUP_ALERT_WEBHOOK_URL" ]]; then
    jq -nc \
      --arg event "restore_drill" \
      --arg ts "$TS" \
      --arg host "$(hostname -f 2>/dev/null || hostname)" \
      --arg status "$STATUS" \
      --arg details "$DETAILS" \
      --argjson durationSeconds "$duration" \
      '{event:$event, timestamp:$ts, host:$host, status:$status, details:$details, durationSeconds:$durationSeconds}' \
    | curl -fsS --max-time 10 -X POST -H 'Content-Type: application/json' \
        --data @- "$BACKUP_ALERT_WEBHOOK_URL" >/dev/null 2>&1 || true
  fi
}

cleanup() {
  log "Tearing down sacrificial container ${CONTAINER_NAME}…"
  docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
  rm -rf "${TMP_DIR:-}"
  report
}
trap cleanup EXIT

# ───── Locate latest archive via manifests/latest.json ──────────────────────
log "Authorising B2 CLI…"
b2 authorize-account "$B2_ACCOUNT_ID" "$B2_APPLICATION_KEY" >> "$LOG_FILE" 2>&1

TMP_DIR="$(mktemp -d -t sp-drill-XXXX)"
MANIFEST_LOCAL="${TMP_DIR}/manifest.json"

log "Downloading manifests/latest.json…"
b2 download-file-by-name "$B2_BUCKET" "manifests/latest.json" "$MANIFEST_LOCAL" >> "$LOG_FILE" 2>&1

MONGO_KEY="$(jq -r '.mongo.key' "$MANIFEST_LOCAL")"
EXPECTED_SHA="$(jq -r '.mongo.sha256' "$MANIFEST_LOCAL")"
log "Latest archive: ${MONGO_KEY}"
log "Expected sha256: ${EXPECTED_SHA}"

# ───── Download + verify + decrypt ──────────────────────────────────────────
ENCRYPTED_PATH="${TMP_DIR}/mongo.archive.gz.age"
ARCHIVE_PATH="${TMP_DIR}/mongo.archive.gz"

log "Downloading ${MONGO_KEY}…"
b2 download-file-by-name "$B2_BUCKET" "$MONGO_KEY" "$ENCRYPTED_PATH" >> "$LOG_FILE" 2>&1

ACTUAL_SHA="$(sha256sum "$ENCRYPTED_PATH" | awk '{print $1}')"
if [[ "$ACTUAL_SHA" != "$EXPECTED_SHA" ]]; then
  DETAILS="sha256 mismatch: expected=${EXPECTED_SHA} got=${ACTUAL_SHA}"
  log "FATAL: ${DETAILS}"
  exit 3
fi
log "  sha256 verified."

log "Decrypting via age…"
age -d -i "$AGE_KEY_FILE" -o "$ARCHIVE_PATH" "$ENCRYPTED_PATH"
log "  decrypted: $(stat -c '%s' "$ARCHIVE_PATH") bytes"

# ───── Spin up sacrificial mongo:8 ──────────────────────────────────────────
log "Starting sacrificial mongo:8 on 127.0.0.1:${DRILL_PORT}…"
docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
docker run -d --name "$CONTAINER_NAME" \
  -p "127.0.0.1:${DRILL_PORT}:27017" \
  -e MONGO_INITDB_ROOT_USERNAME=drill \
  -e MONGO_INITDB_ROOT_PASSWORD="$DRILL_ROOT_PASSWORD" \
  mongo:8 >> "$LOG_FILE" 2>&1

# Wait for mongo to accept connections (up to 60s).
log "Waiting for mongo to accept connections…"
for i in {1..60}; do
  if docker exec "$CONTAINER_NAME" mongosh --quiet \
       -u drill -p "$DRILL_ROOT_PASSWORD" --authenticationDatabase admin \
       --eval 'db.adminCommand({ ping: 1 }).ok' 2>/dev/null | grep -q '^1$'; then
    log "  mongo ready after ${i}s"
    break
  fi
  sleep 1
done

# ───── Restore the archive ──────────────────────────────────────────────────
log "Streaming mongorestore into sacrificial container…"
docker exec -i "$CONTAINER_NAME" mongorestore --archive --gzip \
  -u drill -p "$DRILL_ROOT_PASSWORD" --authenticationDatabase admin \
  < "$ARCHIVE_PATH" >> "$LOG_FILE" 2>&1

# ───── Smoke assertions ─────────────────────────────────────────────────────
log "Running smoke assertions…"

SMOKE_RESULT="$(docker exec "$CONTAINER_NAME" mongosh --quiet \
  -u drill -p "$DRILL_ROOT_PASSWORD" --authenticationDatabase admin \
  soulpilates --eval '
    JSON.stringify({
      users:               db.users.countDocuments(),
      invoices:            db.invoices.countDocuments(),
      clientPackages:      db.clientPackages.countDocuments(),
      ownerDistributions:  db.ownerDistributions.countDocuments(),
      merchandiseSkus:     db.merchandiseSkus.countDocuments()
    });
  ')"

log "  smoke counts: ${SMOKE_RESULT}"

USERS="$(echo "$SMOKE_RESULT"               | jq -r '.users // 0')"
INVOICES="$(echo "$SMOKE_RESULT"            | jq -r '.invoices // 0')"
PACKAGES="$(echo "$SMOKE_RESULT"            | jq -r '.clientPackages // 0')"
DISTRIBUTIONS="$(echo "$SMOKE_RESULT"       | jq -r '.ownerDistributions // 0')"
SKUS="$(echo "$SMOKE_RESULT"                | jq -r '.merchandiseSkus // 0')"

if (( USERS > 0 )) && (( INVOICES > 0 )) && (( PACKAGES > 0 )) && (( DISTRIBUTIONS > 0 )) && (( SKUS >= 0 )); then
  STATUS="DRILL_OK"
  DETAILS="users=${USERS} invoices=${INVOICES} packages=${PACKAGES} distributions=${DISTRIBUTIONS} skus=${SKUS}"
  log "DRILL OK: ${DETAILS}"
  exit 0
else
  STATUS="DRILL_FAIL"
  DETAILS="smoke counts below threshold: users=${USERS} invoices=${INVOICES} packages=${PACKAGES} distributions=${DISTRIBUTIONS} skus=${SKUS}"
  log "DRILL FAIL: ${DETAILS}"
  exit 4
fi
