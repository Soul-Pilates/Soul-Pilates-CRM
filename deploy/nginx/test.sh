#!/usr/bin/env bash
# Test both vhosts with disposable credentials and no network or published ports.
set -euo pipefail
cd "$(dirname "$0")"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/conf.d"
cp production.conf staging.conf "$tmp/conf.d/"
for domain in soulpilates.com.vn staging.soulpilates.com.vn; do
  dir="$tmp/live/$domain"
  mkdir -p "$dir"
  openssl req -x509 -nodes -newkey rsa:2048 -days 1 -subj "/CN=$domain" \
    -keyout "$dir/privkey.pem" -out "$dir/fullchain.pem" 2>"$tmp/openssl.log" ||
    { cat "$tmp/openssl.log" >&2; exit 1; }
done
docker run --rm --network none -v "$tmp/conf.d:/etc/nginx/conf.d:ro" \
  -v "$tmp/live:/etc/letsencrypt/live:ro" --entrypoint nginx nginx:1.28-alpine -t
