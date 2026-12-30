#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
if (( $# > 1 )) || [[ -e prod.env || $PWD == /opt/soulpilates ]]; then
  echo "Usage: scripts/deploy-staging.sh [branch] in a separate staging checkout" >&2
  exit 2
fi
source deploy/lib/release.bash
release staging "${1-develop}" both
