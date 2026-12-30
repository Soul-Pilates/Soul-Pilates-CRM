#!/usr/bin/env bash
set -euo pipefail
cd /opt/soulpilates

mode=local
target=both
version=
case "${1-both}" in
  backend|frontend|both) target=${1-both} ;;
  --ghcr) mode=ghcr ;;
  --version) mode=ghcr; version=${2:?Expected full commit SHA} ;;
  *) echo "Usage: $0 [backend|frontend|both|--ghcr|--version FULL_SHA]" >&2; exit 2 ;;
esac
[[ $# -le 1 || ( $# == 2 && -n $version ) ]] || exit 2
echo "PRODUCTION: deploying $target via $mode from ${version:-origin/main}. Ctrl-C within 4s to abort."
sleep 4
source deploy/lib/release.bash
release prod main "$target" "$mode" "$version"
