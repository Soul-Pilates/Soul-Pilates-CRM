#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Backup Retention Prune (P4-S11)
#
#  Implements a grandfather-father-son schedule:
#    • Keep the most recent 14 daily archives.
#    • Keep one archive per ISO week (Mon-based) for the most recent 8 weeks.
#    • Keep one archive per calendar month for the most recent 12 months.
#    • Delete everything else.
#
#  Object-Lock-protected files (younger than the bucket's retention period)
#  are simply un-deletable — b2 returns an error and we tolerate it silently.
#  This is the intended ransomware mitigation: even a compromised host cannot
#  delete recent backups.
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

: "${B2_BUCKET:?B2_BUCKET not set}"

# Retention dial (Q4-S11-2 default: 14 / 8 / 12).
RETAIN_DAILY="${RETAIN_DAILY:-14}"
RETAIN_WEEKLY="${RETAIN_WEEKLY:-8}"
RETAIN_MONTHLY="${RETAIN_MONTHLY:-12}"

log() { printf '[prune %s] %s\n' "$(date -u +%H:%M:%SZ)" "$*"; }

# Extract ISO date (YYYY-MM-DD) from a key shaped:
#   mongo/2026/05/11/mongo-2026-05-11T19-00-00Z.archive.gz.age
key_to_iso_date() {
  # Pull "2026-05-11" out of the timestamped filename segment.
  sed -nE 's|.*mongo-([0-9]{4})-([0-9]{2})-([0-9]{2})T.*|\1-\2-\3|p' <<< "$1"
}

log "Listing mongo/ archives in b2:${B2_BUCKET}…"
# `b2 ls` with --recursive emits one path per line.
ALL_KEYS="$(b2 ls --recursive "$B2_BUCKET" "mongo/" | sort)"

if [[ -z "$ALL_KEYS" ]]; then
  log "No mongo archives present — nothing to prune."
  exit 0
fi

# Build three "keepers" sets:
#   • last $RETAIN_DAILY distinct dates (newest first)
#   • last $RETAIN_WEEKLY distinct ISO weeks (one representative each — newest in each week)
#   • last $RETAIN_MONTHLY distinct YYYY-MM (one representative each — newest in each month)
KEEP_KEYS_FILE="$(mktemp)"
trap 'rm -f "$KEEP_KEYS_FILE"' EXIT

# Newest-first by string sort (works because keys embed ISO 8601 timestamps).
NEWEST_FIRST="$(echo "$ALL_KEYS" | tac)"

# 1) Daily keepers: first $RETAIN_DAILY distinct dates.
seen_dates=""
daily_count=0
while IFS= read -r key; do
  d="$(key_to_iso_date "$key")"
  [[ -z "$d" ]] && continue
  if [[ ",$seen_dates," != *",$d,"* ]]; then
    seen_dates="$seen_dates,$d"
    daily_count=$((daily_count + 1))
    echo "$key" >> "$KEEP_KEYS_FILE"
    [[ $daily_count -ge $RETAIN_DAILY ]] && break
  fi
done <<< "$NEWEST_FIRST"

# 2) Weekly keepers: one per distinct YYYY-Www, for the last $RETAIN_WEEKLY weeks.
seen_weeks=""
weekly_count=0
while IFS= read -r key; do
  d="$(key_to_iso_date "$key")"
  [[ -z "$d" ]] && continue
  iso_week="$(date -d "$d" -u +%G-W%V 2>/dev/null || echo "")"
  [[ -z "$iso_week" ]] && continue
  if [[ ",$seen_weeks," != *",$iso_week,"* ]]; then
    seen_weeks="$seen_weeks,$iso_week"
    weekly_count=$((weekly_count + 1))
    echo "$key" >> "$KEEP_KEYS_FILE"
    [[ $weekly_count -ge $RETAIN_WEEKLY ]] && break
  fi
done <<< "$NEWEST_FIRST"

# 3) Monthly keepers: one per distinct YYYY-MM, for the last $RETAIN_MONTHLY months.
seen_months=""
monthly_count=0
while IFS= read -r key; do
  d="$(key_to_iso_date "$key")"
  [[ -z "$d" ]] && continue
  month="${d:0:7}"  # YYYY-MM
  if [[ ",$seen_months," != *",$month,"* ]]; then
    seen_months="$seen_months,$month"
    monthly_count=$((monthly_count + 1))
    echo "$key" >> "$KEEP_KEYS_FILE"
    [[ $monthly_count -ge $RETAIN_MONTHLY ]] && break
  fi
done <<< "$NEWEST_FIRST"

# Unique keepers.
sort -u "$KEEP_KEYS_FILE" -o "$KEEP_KEYS_FILE"
KEEPER_COUNT="$(wc -l < "$KEEP_KEYS_FILE" | tr -d ' ')"
log "Keeper count: ${KEEPER_COUNT} (daily=${daily_count} weekly=${weekly_count} monthly=${monthly_count})."

# Delete every key not in keepers.
deleted=0
locked=0
while IFS= read -r key; do
  if grep -Fxq "$key" "$KEEP_KEYS_FILE"; then
    continue
  fi
  # b2 hide-file is the soft-delete path; for compliance-locked files this
  # returns non-zero, which we tolerate.
  if b2 delete-file-version "$key" "$(b2 ls --long "$B2_BUCKET" "$key" | head -1 | awk '{print $1}')" >/dev/null 2>&1; then
    deleted=$((deleted + 1))
  else
    locked=$((locked + 1))
  fi
done <<< "$ALL_KEYS"

log "Pruned mongo: deleted=${deleted}, lock-retained=${locked}."

# RustFS side: rclone sync already mirrors the source. Object Lock on the
# bucket protects historical versions for the configured retention window.
# We intentionally do NOT prune rustfs/ — it tracks the live state.

log "DONE."
