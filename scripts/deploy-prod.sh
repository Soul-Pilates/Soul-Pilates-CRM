#!/usr/bin/env bash
set -euo pipefail
cd /opt/soulpilates

case "${1-both}" in
  backend|frontend|both) target=${1-both} ;;
  *) echo "Usage: $0 [backend|frontend|both]" >&2; exit 2 ;;
esac
(( $# <= 1 )) || exit 2
echo "PRODUCTION: deploying $target from origin/main. Ctrl-C within 4s to abort."
sleep 4
source deploy/lib/release.bash
release prod main "$target"
