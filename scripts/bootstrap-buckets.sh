#!/usr/bin/env bash
# Soul Pilates — RustFS bucket bootstrap (bash)
# Idempotently creates the public bucket and grants anonymous read.
set -euo pipefail

ENDPOINT="${RUSTFS_ENDPOINT:-http://localhost:9100}"
ALIAS="${RUSTFS_ALIAS:-spilates}"
BUCKET="${RUSTFS_BUCKET:-soulpilates-public}"
ACCESS_KEY="${RUSTFS_ACCESS_KEY:-rustfsadmin}"
SECRET_KEY="${RUSTFS_SECRET_KEY:-rustfsadmin123}"

if ! command -v mc >/dev/null 2>&1; then
  echo "mc (MinIO Client) not found on PATH." >&2
  echo "Install: https://min.io/docs/minio/linux/reference/minio-mc.html" >&2
  exit 1
fi

echo "[1/3] Setting mc alias '$ALIAS' -> $ENDPOINT"
mc alias set "$ALIAS" "$ENDPOINT" "$ACCESS_KEY" "$SECRET_KEY" >/dev/null

echo "[2/3] Creating bucket '$BUCKET' (if missing)"
mc mb --ignore-existing "$ALIAS/$BUCKET" >/dev/null

echo "[3/3] Setting anonymous read on '$BUCKET'"
mc anonymous set download "$ALIAS/$BUCKET" >/dev/null

echo
echo "Done. Public URL base: $ENDPOINT/$BUCKET"
