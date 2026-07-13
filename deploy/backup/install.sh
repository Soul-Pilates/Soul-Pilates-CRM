#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
#  Soul Pilates — Backup Installer (P4-S11)
#
#  One-shot host setup. Run with sudo after the day-zero B2 setup (see
#  deploy/RUNBOOK.md §11.2).
#
#    sudo bash deploy/backup/install.sh
#
#  Idempotent — safe to re-run after every git pull.
#
#  Bismillah.
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail

SOULPILATES_ROOT="${SOULPILATES_ROOT:-/opt/soulpilates}"
PROD_ENV_FILE="${PROD_ENV_FILE:-${SOULPILATES_ROOT}/prod.env}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ $EUID -ne 0 ]]; then
  echo "This installer must run as root (sudo)." >&2
  exit 1
fi

if [[ ! -r "$PROD_ENV_FILE" ]]; then
  echo "FATAL: cannot read $PROD_ENV_FILE" >&2
  echo "Copy prod.env.sample → prod.env and fill in the B2_*, AGE_RECIPIENT, AGE_KEY_FILE values first." >&2
  exit 2
fi

set -a
# shellcheck disable=SC1090
source "$PROD_ENV_FILE"
set +a

: "${B2_ACCOUNT_ID:?B2_ACCOUNT_ID not set in prod.env}"
: "${B2_APPLICATION_KEY:?B2_APPLICATION_KEY not set in prod.env}"
: "${B2_BUCKET:?B2_BUCKET not set in prod.env}"
: "${AGE_RECIPIENT:?AGE_RECIPIENT not set in prod.env}"
: "${AGE_KEY_FILE:?AGE_KEY_FILE not set in prod.env}"

# ───── 1. Verify required binaries ──────────────────────────────────────────
echo "▸ Checking required binaries…"

missing=()
for bin in docker jq curl openssl tac sha256sum; do
  if ! command -v "$bin" >/dev/null 2>&1; then
    missing+=("$bin")
  fi
done

# Special-cases for binaries that come from non-apt sources.
if ! command -v b2 >/dev/null 2>&1; then
  missing+=("b2 (install via: pip3 install --user b2 -- see https://www.backblaze.com/b2/docs/quick_command_line.html)")
fi
if ! command -v rclone >/dev/null 2>&1; then
  missing+=("rclone (install via: apt-get install -y rclone)")
fi
if ! command -v age >/dev/null 2>&1; then
  missing+=("age (install via: apt-get install -y age, or https://github.com/FiloSottile/age/releases)")
fi

if (( ${#missing[@]} > 0 )); then
  echo "FATAL: missing dependencies:" >&2
  for m in "${missing[@]}"; do
    echo "    • $m" >&2
  done
  echo
  echo "On Debian/Ubuntu:"
  echo "    sudo apt-get update"
  echo "    sudo apt-get install -y rclone age jq curl openssl"
  echo "    sudo pip3 install b2"
  exit 3
fi

echo "  ✓ All binaries present."

# ───── 2. Make scripts executable ───────────────────────────────────────────
echo "▸ Making scripts executable…"
chmod +x "$SCRIPT_DIR"/*.sh
echo "  ✓"

# ───── 3. Verify age key exists ─────────────────────────────────────────────
echo "▸ Verifying age key file…"
if [[ ! -r "$AGE_KEY_FILE" ]]; then
  cat >&2 <<EOF
FATAL: AGE_KEY_FILE=${AGE_KEY_FILE} does not exist or is not readable.

If you have not generated an age keypair yet, run:
    age-keygen -o ${AGE_KEY_FILE}
    chmod 600 ${AGE_KEY_FILE}

Then copy the public-key line ("# public key: age1…") into prod.env as:
    AGE_RECIPIENT=age1…

AND print the private key (the file you just created) and store the printed
copy in the studio safe. If this host dies, the offline copy is your only
recovery path.
EOF
  exit 4
fi
chmod 600 "$AGE_KEY_FILE" || true
echo "  ✓ $AGE_KEY_FILE (chmod 600 enforced)"

# ───── 4. Authorise B2 CLI and sanity-check bucket access ───────────────────
echo "▸ Authorising B2 CLI and listing bucket…"
b2 authorize-account "$B2_ACCOUNT_ID" "$B2_APPLICATION_KEY" >/dev/null
if ! b2 ls "$B2_BUCKET" >/dev/null 2>&1; then
  echo "FATAL: cannot list b2:${B2_BUCKET}. Check credentials and bucket name." >&2
  exit 5
fi
echo "  ✓ b2:${B2_BUCKET} is reachable."

# ───── 5. Configure rclone B2 remote ────────────────────────────────────────
echo "▸ Configuring rclone B2 remote 'b2'…"
RCLONE_CONFIG_DIR="${RCLONE_CONFIG_DIR:-/root/.config/rclone}"
mkdir -p "$RCLONE_CONFIG_DIR"
RCLONE_CONF="${RCLONE_CONFIG_DIR}/rclone.conf"
if [[ -f "$RCLONE_CONF" ]] && grep -q '^\[b2\]' "$RCLONE_CONF"; then
  # Replace existing [b2] block.
  awk '
    BEGIN { skip = 0 }
    /^\[b2\]$/ { skip = 1; next }
    /^\[/ && skip == 1 { skip = 0 }
    skip == 0 { print }
  ' "$RCLONE_CONF" > "${RCLONE_CONF}.tmp"
  mv "${RCLONE_CONF}.tmp" "$RCLONE_CONF"
fi
cat >> "$RCLONE_CONF" <<EOF

[b2]
type = b2
account = ${B2_ACCOUNT_ID}
key = ${B2_APPLICATION_KEY}
hard_delete = false
EOF
chmod 600 "$RCLONE_CONF"
echo "  ✓ ${RCLONE_CONF}"

# ───── 6. Write cron entries ────────────────────────────────────────────────
echo "▸ Writing /etc/cron.d/soulpilates-backup…"
# 02:00 Asia/Ho_Chi_Minh = 19:00 UTC (the studio is UTC+7)
# 03:00 Sunday Asia/Ho_Chi_Minh = 20:00 Saturday UTC
cat > /etc/cron.d/soulpilates-backup <<EOF
# Soul Pilates — backup automation (managed by deploy/backup/install.sh)
#
# All times in UTC. Local equivalents (Asia/Ho_Chi_Minh, UTC+7):
#   19:00 UTC  =  02:00 ICT      → nightly backup
#   20:00 UTC Sat = 03:00 ICT Sun → weekly restore drill
SHELL=/bin/bash
PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin

0 19 * * *   root  ${SCRIPT_DIR}/run-nightly.sh    >> /var/log/soulpilates/cron.log 2>&1
0 20 * * 6   root  ${SCRIPT_DIR}/drill-restore.sh  >> /var/log/soulpilates/cron.log 2>&1
EOF
chmod 644 /etc/cron.d/soulpilates-backup

mkdir -p /var/log/soulpilates
chmod 755 /var/log/soulpilates

echo "  ✓ /etc/cron.d/soulpilates-backup"

# ───── 7. Done ──────────────────────────────────────────────────────────────
cat <<EOF

──────────────────────────────────────────────────────────────────
 ✅ Backup automation installed.

 Scheduled jobs:
   • Nightly backup       : 19:00 UTC daily   (02:00 ICT)
   • Weekly restore drill : 20:00 UTC Sat     (03:00 ICT Sunday)

 Logs:
   /var/log/soulpilates/run-nightly-<ts>.log
   /var/log/soulpilates/drill-restore-<ts>.log
   /var/log/soulpilates/cron.log

 Next steps:
   1. Run a forced backup now to seed B2:
        sudo ${SCRIPT_DIR}/run-nightly.sh
   2. Run a forced drill to confirm restore works:
        sudo ${SCRIPT_DIR}/drill-restore.sh
   3. Verify webhook receives DRILL_OK (if BACKUP_ALERT_WEBHOOK_URL is set).

 See deploy/RUNBOOK.md §11 for the full procedure.
──────────────────────────────────────────────────────────────────
EOF
