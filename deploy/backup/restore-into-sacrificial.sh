#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Restore into Sacrificial Container (P4-S11)
#
#  Spins up a one-shot mongo:8 container on 127.0.0.1:27018 (isolated from the
#  production stack), restores the latest archive into it, and LEAVES IT
#  RUNNING so the operator can mongosh in and read data without risk.
#
#  Use cases:
#    • "Did last night's backup actually contain what I expect?"
#    • Incident triage: read a value that's been corrupted in prod without
#      touching live data.
#    • Manual verification during the initial slice rollout.
#
#  After triage, tear down with:
#    docker rm -f soulpilates-restore-sacrificial
#
#  Bismillah.
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail

SOULPILATES_ROOT="${SOULPILATES_ROOT:-/opt/soulpilates}"
PROD_ENV_FILE="${PROD_ENV_FILE:-${SOULPILATES_ROOT}/prod.env}"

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
: "${AGE_KEY_FILE:?AGE_KEY_FILE not set in prod.env}"

ARCHIVE_KEY="${1:-}"
CONTAINER_NAME="soulpilates-restore-sacrificial"
PORT="${PORT:-27018}"
ROOT_PASSWORD="$(openssl rand -hex 16)"

TMP_DIR="$(mktemp -d -t sp-sacri-XXXX)"
trap 'rm -rf "$TMP_DIR"' EXIT

echo "▸ Authorising B2…"
b2 authorize-account "$B2_ACCOUNT_ID" "$B2_APPLICATION_KEY" >/dev/null

if [[ -z "$ARCHIVE_KEY" ]]; then
  MANIFEST_LOCAL="${TMP_DIR}/manifest.json"
  b2 download-file-by-name "$B2_BUCKET" "manifests/latest.json" "$MANIFEST_LOCAL" >/dev/null
  ARCHIVE_KEY="$(jq -r '.mongo.key' "$MANIFEST_LOCAL")"
  echo "▸ Using latest: ${ARCHIVE_KEY}"
else
  echo "▸ Using specified: ${ARCHIVE_KEY}"
fi

ENCRYPTED_PATH="${TMP_DIR}/mongo.archive.gz.age"
ARCHIVE_PATH="${TMP_DIR}/mongo.archive.gz"

b2 download-file-by-name "$B2_BUCKET" "$ARCHIVE_KEY" "$ENCRYPTED_PATH" >/dev/null
echo "▸ Decrypting…"
age -d -i "$AGE_KEY_FILE" -o "$ARCHIVE_PATH" "$ENCRYPTED_PATH"

echo "▸ Starting sacrificial mongo:8 on 127.0.0.1:${PORT}…"
docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
docker run -d --name "$CONTAINER_NAME" \
  -p "127.0.0.1:${PORT}:27017" \
  -e MONGO_INITDB_ROOT_USERNAME=drill \
  -e MONGO_INITDB_ROOT_PASSWORD="$ROOT_PASSWORD" \
  mongo:8 >/dev/null

# Wait for it to come up.
for i in {1..60}; do
  if docker exec "$CONTAINER_NAME" mongosh --quiet \
       -u drill -p "$ROOT_PASSWORD" --authenticationDatabase admin \
       --eval 'db.adminCommand({ping:1}).ok' 2>/dev/null | grep -q '^1$'; then
    break
  fi
  sleep 1
done

echo "▸ Restoring…"
docker exec -i "$CONTAINER_NAME" mongorestore --archive --gzip \
  -u drill -p "$ROOT_PASSWORD" --authenticationDatabase admin \
  < "$ARCHIVE_PATH"

cat <<EOF

──────────────────────────────────────────────────────────────────
 ✅ Sacrificial restore complete.

 Connect via mongosh:
   mongosh "mongodb://drill:${ROOT_PASSWORD}@127.0.0.1:${PORT}/?authSource=admin"

 Switch to the studio database:
   use soulpilates

 When done:
   docker rm -f ${CONTAINER_NAME}
──────────────────────────────────────────────────────────────────
EOF
