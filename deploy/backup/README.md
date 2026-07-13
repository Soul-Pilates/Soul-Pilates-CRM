# Soul Pilates — Backup Automation (P4-S11)

> *Bismillah ar-Rahman ar-Raheem.*

This directory contains the host-side automation for Soul Pilates' off-box backups to Backblaze B2.

**The canonical procedure** — day-zero setup, restore-from-disaster runbook, troubleshooting — lives in [`deploy/RUNBOOK.md §11`](../RUNBOOK.md#11-backups-mongo--rustfs). This README is just a directory index.

## What lives here

| Script                            | Purpose                                                                                                  |
|-----------------------------------|----------------------------------------------------------------------------------------------------------|
| [`install.sh`](./install.sh)      | One-shot host installer. Verifies binaries, writes cron, configures rclone & B2 CLI. Run with `sudo`.    |
| [`run-nightly.sh`](./run-nightly.sh) | Nightly backup pipeline (cron 02:00 ICT). Streams `mongodump` → `age` → B2, then rclone-syncs RustFS. |
| [`prune.sh`](./prune.sh)          | Retention pruner (14 daily / 8 weekly / 12 monthly). Tolerates Object-Lock-retained files.               |
| [`drill-restore.sh`](./drill-restore.sh) | Weekly automated restore drill (cron 03:00 Sunday ICT) into a sacrificial mongo:8 container.      |
| [`restore-from-disaster.sh`](./restore-from-disaster.sh) | Operator-facing live-restore. Typed-confirmation gate. **Read RUNBOOK §11.3 first.**  |
| [`restore-into-sacrificial.sh`](./restore-into-sacrificial.sh) | Triage helper. Restores to an isolated mongo:8 on `127.0.0.1:27018` for read-only triage. |

## Key configuration (in `prod.env`)

```
B2_ACCOUNT_ID=...
B2_APPLICATION_KEY=...
B2_BUCKET=soulpilates-backups
AGE_RECIPIENT=age1...            # public key — used for encryption
AGE_KEY_FILE=/root/.age/soulpilates.key   # private key — used for decryption
BACKUP_ALERT_WEBHOOK_URL=        # optional: Discord/Slack inbound webhook
```

## Quick reference

```bash
# Force a nightly backup right now (e.g. after install):
sudo /opt/soulpilates/deploy/backup/run-nightly.sh

# Force the restore drill:
sudo /opt/soulpilates/deploy/backup/drill-restore.sh

# Triage: restore latest into an isolated mongo on :27018
sudo /opt/soulpilates/deploy/backup/restore-into-sacrificial.sh
# Then: mongosh "mongodb://drill:<printed-password>@127.0.0.1:27018/?authSource=admin"

# Disaster recovery (overwrites live data — typed prompt required):
sudo /opt/soulpilates/deploy/backup/restore-from-disaster.sh --latest
```

> *And from Allah is success.*
