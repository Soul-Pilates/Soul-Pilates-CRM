#!/usr/bin/env bash
# ─────────────────────────────────────────────────────────────────────────────
# Copy the PRODUCTION database into the STAGING database.
#   • Read-only on production (mongodump only).
#   • Restores with --drop into the staging mongo (own instance).
#   • Anonymizes PII by default so real customer emails/phones never live in
#     staging and test emails can't reach real people. Also blanks Stripe keys.
#
# Usage:   scripts/sync-staging-db.sh            # sync + anonymize (default)
#          ANONYMIZE=0 scripts/sync-staging-db.sh # exact copy, no scrubbing
# ─────────────────────────────────────────────────────────────────────────────
set -euo pipefail

PROD_ENV="${PROD_ENV:-/opt/soulpilates/prod.env}"
STG_ENV="${STG_ENV:-/opt/soulpilates-staging/staging.env}"
PROD_MONGO="${PROD_MONGO:-soulpilates-prod-mongo}"
STG_MONGO="${STG_MONGO:-soulpilates-staging-mongo}"
ANONYMIZE="${ANONYMIZE:-1}"
DB="soulpilates"

get() { grep -oP "(?<=^$1=).*" "$2"; }
PMU=$(get MONGO_USER "$PROD_ENV"); PMP=$(get MONGO_PASSWORD "$PROD_ENV")
SMU=$(get MONGO_USER "$STG_ENV");  SMP=$(get MONGO_PASSWORD "$STG_ENV")

tmp=$(mktemp /tmp/sp-sync.XXXX.gz)
trap 'rm -f "$tmp"' EXIT

echo "→ dumping production DB (read-only)…"
docker exec -e U="$PMU" -e P="$PMP" "$PROD_MONGO" sh -c \
  'mongodump -u "$U" -p "$P" --authenticationDatabase admin --db '"$DB"' --archive --gzip' > "$tmp"
echo "   dump size: $(du -h "$tmp" | cut -f1)"

echo "→ restoring into staging DB (--drop)…"
docker exec -i -e U="$SMU" -e P="$SMP" "$STG_MONGO" sh -c \
  'mongorestore -u "$U" -p "$P" --authenticationDatabase admin --archive --gzip --drop' < "$tmp"

if [ "$ANONYMIZE" = "1" ]; then
  echo "→ scrubbing PII + secrets in staging…"
  docker exec -e U="$SMU" -e P="$SMP" "$STG_MONGO" mongosh --quiet -u "$SMU" -p "$SMP" --authenticationDatabase admin --eval '
    var db = db.getSiblingDB("soulpilates");
    var i = 0;
    db.Clients.find({}).forEach(function(c){ i++; db.Clients.updateOne({_id:c._id},{$set:{Email:"client"+i+"@staging.local", PhoneNumber:"09000"+String(i).padStart(5,"0")}}); });
    i = 0; db.CustomerAccounts.find({}).forEach(function(c){ i++; db.CustomerAccounts.updateOne({_id:c._id},{$set:{Email:"cust"+i+"@staging.local"}}); });
    db.Attendances.updateMany({}, {$set:{ClientEmail:"attendee@staging.local", ClientPhone:"0900000000"}});
    db.EmailLogs.deleteMany({});
    db.Settings.updateMany({}, {$set:{StripeEnabled:false, StripeSecretKeyEncrypted:"", StripePublishableKeyEncrypted:"", StripeWebhookSecretEncrypted:""}});
    print("   scrubbed clients/customers/attendees emails+phones, cleared email log + stripe keys");
  '
fi

echo "✓ staging DB synced from production$( [ "$ANONYMIZE" = "1" ] && echo " (PII + Stripe scrubbed)" )."
echo "  (staging admin login = production admin credentials after sync)"
