#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Disaster Restore (P4-S11)
#
#  This script restores a backup archive into the LIVE production Mongo
#  container. It is the genuine disaster-recovery path and is gated behind
#  a typed-confirmation prompt because a mistake here destroys live data.
#
#  Usage:
#    sudo bash restore-from-disaster.sh --latest
#    sudo bash restore-from-disaster.sh --archive-key mongo/2026/05/11/mongo-2026-05-11T19-00-00Z.archive.gz.age
#
#  Prerequisites: the production stack must be UP and the mongo container
#  must be healthy. If both are down (host loss), spin up a fresh stack via
#  the RUNBOOK §4 first, then run this script with --latest.
#
#  Bismillah.
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail

SOULPILATES_ROOT="${SOULPILATES_ROOT:-/opt/soulpilates}"
PROD_ENV_FILE="${PROD_ENV_FILE:-${SOULPILATES_ROOT}/prod.env}"
COMPOSE_FILE="${COMPOSE_FILE:-${SOULPILATES_ROOT}/docker-compose.prod.yml}"

usage() {
  cat <<EOF
Usage: $(basename "$0") (--latest | --archive-key KEY) [--yes-i-understand]

  --latest             Restore the archive referenced by manifests/latest.json.
  --archive-key KEY    Restore a specific archive key (mongo/YYYY/MM/DD/mongo-…age).
  --yes-i-understand   Skip the typed confirmation (for automation; not recommended).

EOF
  exit 1
}

ARCHIVE_KEY=""
USE_LATEST="false"
SKIP_CONFIRM="false"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --latest)            USE_LATEST="true"; shift ;;
    --archive-key)       ARCHIVE_KEY="$2"; shift 2 ;;
    --yes-i-understand)  SKIP_CONFIRM="true"; shift ;;
    -h|--help)           usage ;;
    *)                   echo "Unknown arg: $1" >&2; usage ;;
  esac
done

if [[ "$USE_LATEST" != "true" && -z "$ARCHIVE_KEY" ]]; then
  usage
fi

if [[ ! -r "$PROD_ENV_FILE" ]]; then
  echo "FATAL: cannot read $PROD_ENV_FILE" >&2
  exit 2
fi
set -a
# shellcheck disable=SC1090
source "$PROD_ENV_FILE"
set +a

: "${MONGO_USER:?}"
: "${MONGO_PASSWORD:?}"
: "${B2_ACCOUNT_ID:?}"
: "${B2_APPLICATION_KEY:?}"
: "${B2_BUCKET:?}"
: "${AGE_KEY_FILE:?AGE_KEY_FILE (age private key path) not set in prod.env}"

echo
echo "──────────────────────────────────────────────────────────────────"
echo " Soul Pilates — Disaster Restore"
echo "──────────────────────────────────────────────────────────────────"
echo " This will OVERWRITE the live 'soulpilates' database in mongo."
echo " Existing data will be lost. This is a one-way operation."
echo "──────────────────────────────────────────────────────────────────"
echo

if [[ "$SKIP_CONFIRM" != "true" ]]; then
  read -r -p "Type 'I UNDERSTAND' to continue: " CONFIRM
  if [[ "$CONFIRM" != "I UNDERSTAND" ]]; then
    echo "Aborted." >&2
    exit 10
  fi
fi

TMP_DIR="$(mktemp -d -t sp-restore-XXXX)"
trap 'rm -rf "$TMP_DIR"' EXIT

echo "▸ Authorising B2…"
b2 authorize-account "$B2_ACCOUNT_ID" "$B2_APPLICATION_KEY" >/dev/null

if [[ "$USE_LATEST" == "true" ]]; then
  MANIFEST_LOCAL="${TMP_DIR}/manifest.json"
  echo "▸ Fetching manifests/latest.json…"
  b2 download-file-by-name "$B2_BUCKET" "manifests/latest.json" "$MANIFEST_LOCAL" >/dev/null
  ARCHIVE_KEY="$(jq -r '.mongo.key' "$MANIFEST_LOCAL")"
  EXPECTED_SHA="$(jq -r '.mongo.sha256' "$MANIFEST_LOCAL")"
  echo "  Resolved to: ${ARCHIVE_KEY}"
else
  EXPECTED_SHA=""
fi

ENCRYPTED_PATH="${TMP_DIR}/mongo.archive.gz.age"
ARCHIVE_PATH="${TMP_DIR}/mongo.archive.gz"

echo "▸ Downloading ${ARCHIVE_KEY}…"
b2 download-file-by-name "$B2_BUCKET" "$ARCHIVE_KEY" "$ENCRYPTED_PATH" >/dev/null

if [[ -n "$EXPECTED_SHA" ]]; then
  ACTUAL_SHA="$(sha256sum "$ENCRYPTED_PATH" | awk '{print $1}')"
  if [[ "$ACTUAL_SHA" != "$EXPECTED_SHA" ]]; then
    echo "FATAL: sha256 mismatch (expected=${EXPECTED_SHA} got=${ACTUAL_SHA})" >&2
    exit 3
  fi
  echo "  sha256 verified."
fi

echo "▸ Decrypting…"
age -d -i "$AGE_KEY_FILE" -o "$ARCHIVE_PATH" "$ENCRYPTED_PATH"

echo "▸ Restoring into live mongo (--drop)…"
docker compose -f "$COMPOSE_FILE" --env-file "$PROD_ENV_FILE" exec -T mongo \
  mongorestore --archive --gzip --drop \
    -u "$MONGO_USER" -p "$MONGO_PASSWORD" --authenticationDatabase admin \
  < "$ARCHIVE_PATH"

echo
echo "──────────────────────────────────────────────────────────────────"
echo " ✅ Restore complete."
echo
echo " Next steps:"
echo "   1. Restart the backend so any in-memory caches reset:"
echo "        docker compose -f docker-compose.prod.yml --env-file prod.env restart backend"
echo "   2. Sanity-check via the admin UI (login + open a recent invoice)."
echo "   3. If RustFS objects were also lost, restore them with:"
echo "        rclone sync b2:${B2_BUCKET}/rustfs/ ${SOULPILATES_ROOT}/data/rustfs/"
echo "──────────────────────────────────────────────────────────────────"
