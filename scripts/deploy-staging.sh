#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -e prod.env || $PWD == /opt/soulpilates || -n ${COMPOSE_PROJECT_NAME:-} ]]; then
  echo "Use a separate staging checkout without a shared COMPOSE_PROJECT_NAME." >&2
  exit 2
fi
source deploy/lib/release.bash
if [[ ${1:-} == --version ]]; then
  [[ $# == 2 && -n $2 ]] || exit 2
  release staging develop both ghcr "$2"
else
  (( $# <= 1 )) || { echo "Usage: $0 [branch | --version FULL_SHA]" >&2; exit 2; }
  release staging "${1-develop}" both ghcr
fi
