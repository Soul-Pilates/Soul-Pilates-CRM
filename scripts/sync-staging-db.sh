#!/usr/bin/env bash
# Retire the destructive full-database workflow. Never interpret legacy options as consent.
echo 'Full DB restore retired. Use scripts/sync-staging-catalog.sh --dry-run' >&2
exit 2
