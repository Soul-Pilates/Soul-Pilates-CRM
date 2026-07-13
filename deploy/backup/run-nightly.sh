#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Nightly Backup Pipeline (P4-S11)
#
#  Runs from host cron at 02:00 Asia/Ho_Chi_Minh (19:00 UTC).
#  Produces three artefacts in Backblaze B2 per night:
#
#    1. mongo/YYYY/MM/DD/mongo-<ISO8601>.archive.gz.age   (encrypted mongodump)
#    2. rustfs/                                            (rclone sync of object store)
#    3. manifests/YYYY/MM/DD/manifest.json                 (only written when 1+2 succeed)
#
#  Then invokes prune.sh to enforce 14/8/12 retention.
#
#  Hard failures POST a JSON payload to BACKUP_ALERT_WEBHOOK_URL (if set) and
#  exit non-zero so cron emails the host operator.
#
#  Bismillah ar-Rahman ar-Raheem.
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail

# ───── Configuration ─────────────────────────────────────────────────────────
SOULPILATES_ROOT="${SOULPILATES_ROOT:-/opt/soulpilates}"
PROD_ENV_FILE="${PROD_ENV_FILE:-${SOULPILATES_ROOT}/prod.env}"
COMPOSE_FILE="${COMPOSE_FILE:-${SOULPILATES_ROOT}/docker-compose.prod.yml}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
LOG_DIR="${LOG_DIR:-/var/log/soulpilates}"
mkdir -p "$LOG_DIR"

# ───── Load env (must define MONGO_USER, MONGO_PASSWORD, B2_*, AGE_RECIPIENT) ─
if [[ ! -r "$PROD_ENV_FILE" ]]; then
  echo "FATAL: cannot read $PROD_ENV_FILE" >&2
  exit 2
fi
set -a
# shellcheck disable=SC1090
source "$PROD_ENV_FILE"
set +a

: "${MONGO_USER:?MONGO_USER not set in prod.env}"
: "${MONGO_PASSWORD:?MONGO_PASSWORD not set in prod.env}"
: "${B2_ACCOUNT_ID:?B2_ACCOUNT_ID not set in prod.env}"
: "${B2_APPLICATION_KEY:?B2_APPLICATION_KEY not set in prod.env}"
: "${B2_BUCKET:?B2_BUCKET not set in prod.env}"
: "${AGE_RECIPIENT:?AGE_RECIPIENT not set in prod.env (age public key, age1...)}"

# Webhook is optional — alerts are best-effort.
BACKUP_ALERT_WEBHOOK_URL="${BACKUP_ALERT_WEBHOOK_URL:-}"

START_EPOCH="$(date -u +%s)"
TS="$(date -u +%Y-%m-%dT%H-%M-%SZ)"          # filename-safe ISO 8601
YEAR="$(date -u +%Y)"
MONTH="$(date -u +%m)"
DAY="$(date -u +%d)"
MONGO_KEY="mongo/${YEAR}/${MONTH}/${DAY}/mongo-${TS}.archive.gz.age"
MANIFEST_KEY="manifests/${YEAR}/${MONTH}/${DAY}/manifest-${TS}.json"
LOG_FILE="${LOG_DIR}/run-nightly-${TS}.log"

log() {
  printf '[%s] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" | tee -a "$LOG_FILE"
}

alert_failure() {
  local stage="$1"
  local exit_code="$2"
  local message="$3"
  log "FAILURE in stage=${stage} exit=${exit_code}: ${message}"
  if [[ -n "$BACKUP_ALERT_WEBHOOK_URL" ]]; then
    local payload
    payload="$(jq -nc \
      --arg event "backup_failure" \
      --arg stage "$stage" \
      --arg ts "$TS" \
      --arg host "$(hostname -f 2>/dev/null || hostname)" \
      --arg msg "$message" \
      --argjson code "$exit_code" \
      '{event:$event, stage:$stage, timestamp:$ts, host:$host, exitCode:$code, message:$msg}')"
    curl -fsS --max-time 10 -X POST -H 'Content-Type: application/json' \
      --data "$payload" "$BACKUP_ALERT_WEBHOOK_URL" >/dev/null 2>&1 || true
  fi
}

trap 'rc=$?; if [[ $rc -ne 0 ]]; then alert_failure "${CURRENT_STAGE:-unknown}" "$rc" "see ${LOG_FILE}"; fi' EXIT

# ───── B2 CLI authorisation (idempotent — cheap to re-run) ───────────────────
CURRENT_STAGE="b2-authorize"
log "Authorising B2 CLI for account ${B2_ACCOUNT_ID}…"
b2 authorize-account "$B2_ACCOUNT_ID" "$B2_APPLICATION_KEY" >> "$LOG_FILE" 2>&1

# ───── Stage 1: Mongo dump → age → B2 ───────────────────────────────────────
CURRENT_STAGE="mongo-dump"
log "Streaming mongodump → age → B2 ($MONGO_KEY)…"

TMP_DIR="$(mktemp -d -t sp-backup-XXXX)"
trap 'rm -rf "$TMP_DIR"' RETURN  # cleanup on function return; we'll add to global trap too
ENCRYPTED_PATH="${TMP_DIR}/mongo.archive.gz.age"

set -o pipefail
docker compose -f "$COMPOSE_FILE" --env-file "$PROD_ENV_FILE" exec -T mongo \
  mongodump --archive --gzip \
    -u "$MONGO_USER" -p "$MONGO_PASSWORD" --authenticationDatabase admin \
  | age -r "$AGE_RECIPIENT" -o "$ENCRYPTED_PATH"
set +o pipefail

MONGO_BYTES="$(stat -c '%s' "$ENCRYPTED_PATH")"
MONGO_SHA256="$(sha256sum "$ENCRYPTED_PATH" | awk '{print $1}')"
log "  encrypted archive: ${MONGO_BYTES} bytes, sha256=${MONGO_SHA256}"

b2 upload-file "$B2_BUCKET" "$ENCRYPTED_PATH" "$MONGO_KEY" \
  --info "sha256=${MONGO_SHA256}" --info "host=$(hostname)" \
  >> "$LOG_FILE" 2>&1

rm -f "$ENCRYPTED_PATH"

# ───── Stage 2: RustFS sync via rclone ──────────────────────────────────────
CURRENT_STAGE="rustfs-sync"
log "Syncing RustFS objects to b2:${B2_BUCKET}/rustfs/…"

RUSTFS_LOCAL="${SOULPILATES_ROOT}/data/rustfs"
if [[ ! -d "$RUSTFS_LOCAL" ]]; then
  log "  WARNING: ${RUSTFS_LOCAL} does not exist; skipping RustFS sync"
  RUSTFS_OBJECTS=0
  RUSTFS_BYTES=0
else
  # rclone sync is delta-aware; only changed objects upload.
  rclone sync "$RUSTFS_LOCAL" "b2:${B2_BUCKET}/rustfs/" \
    --bwlimit 8M --transfers 4 --checksum --b2-hard-delete=false \
    --log-file="$LOG_FILE" --log-level INFO
  RUSTFS_OBJECTS="$(find "$RUSTFS_LOCAL" -type f | wc -l | tr -d ' ')"
  RUSTFS_BYTES="$(du -sb "$RUSTFS_LOCAL" 2>/dev/null | awk '{print $1}')"
fi
log "  RustFS: ${RUSTFS_OBJECTS} objects / ${RUSTFS_BYTES} bytes"

# ───── Stage 3: Manifest (uploaded LAST — its presence is the "OK" signal) ──
CURRENT_STAGE="manifest"
END_EPOCH="$(date -u +%s)"
DURATION=$(( END_EPOCH - START_EPOCH ))

MANIFEST_PATH="${TMP_DIR}/manifest.json"
jq -n \
  --arg timestamp "$TS" \
  --arg mongoKey "$MONGO_KEY" \
  --argjson mongoSizeBytes "$MONGO_BYTES" \
  --arg mongoSha256 "$MONGO_SHA256" \
  --argjson rustfsObjects "$RUSTFS_OBJECTS" \
  --argjson rustfsSizeBytes "$RUSTFS_BYTES" \
  --argjson durationSeconds "$DURATION" \
  --arg host "$(hostname -f 2>/dev/null || hostname)" \
  '{
    timestamp: $timestamp,
    host: $host,
    status: "OK",
    durationSeconds: $durationSeconds,
    mongo: { key: $mongoKey, sizeBytes: $mongoSizeBytes, sha256: $mongoSha256 },
    rustfs: { objects: $rustfsObjects, sizeBytes: $rustfsSizeBytes }
  }' > "$MANIFEST_PATH"

b2 upload-file "$B2_BUCKET" "$MANIFEST_PATH" "$MANIFEST_KEY" >> "$LOG_FILE" 2>&1

# Also overwrite a fixed "latest" pointer so drill-restore.sh finds it cheaply.
b2 upload-file "$B2_BUCKET" "$MANIFEST_PATH" "manifests/latest.json" >> "$LOG_FILE" 2>&1

rm -rf "$TMP_DIR"

log "Backup complete in ${DURATION}s. Manifest: ${MANIFEST_KEY}"

# ───── Stage 4: Retention prune (best-effort; failure is non-fatal) ─────────
CURRENT_STAGE="prune"
log "Running retention prune…"
if ! bash "${SCRIPT_DIR}/prune.sh" >> "$LOG_FILE" 2>&1; then
  log "  WARNING: prune.sh returned non-zero — investigate, but backup itself succeeded"
fi

# ───── Optional success webhook ─────────────────────────────────────────────
if [[ -n "$BACKUP_ALERT_WEBHOOK_URL" ]]; then
  jq -nc \
    --arg event "backup_success" \
    --arg ts "$TS" \
    --arg host "$(hostname -f 2>/dev/null || hostname)" \
    --arg mongoKey "$MONGO_KEY" \
    --argjson durationSeconds "$DURATION" \
    --argjson mongoSizeBytes "$MONGO_BYTES" \
    --argjson rustfsObjects "$RUSTFS_OBJECTS" \
    '{event:$event, timestamp:$ts, host:$host, durationSeconds:$durationSeconds, mongoKey:$mongoKey, mongoSizeBytes:$mongoSizeBytes, rustfsObjects:$rustfsObjects}' \
  | curl -fsS --max-time 10 -X POST -H 'Content-Type: application/json' \
      --data @- "$BACKUP_ALERT_WEBHOOK_URL" >/dev/null 2>&1 || true
fi

trap - EXIT  # disarm the failure trap on clean exit
log "DONE."
