#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
if [ ! -e payos.mock.env ]; then
  umask 077
  printf 'JwtSettings__Secret=%s\nAdminSeed__Password=%s\n' "$(openssl rand -hex 48)" "$(openssl rand -hex 10)" > payos.mock.env
fi
docker compose -f docker-compose.mock.yml up -d --build
