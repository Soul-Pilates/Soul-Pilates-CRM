#!/usr/bin/env bash
# Real local Git branches, fake Docker and HTTP. Never contacts a VPS.
set -Eeuo pipefail
trap 'echo "Release test failed at line $LINENO" >&2' ERR
cd "$(dirname "$0")/.."
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
for env in prod staging; do
  base=(docker compose -f "docker-compose.$env.yml" --env-file "$env.env.sample")
  "${base[@]}" config -q
  images=$(IMAGE_TAG=test-sha "${base[@]}" -f docker-compose.ghcr.yml config --images)
  for app in backend frontend; do
    grep -Fxq "ghcr.io/soul-pilates/crm-$app:test-sha" <<< "$images"
  done
done
git init -q -b main "$tmp/origin"
mkdir "$tmp/origin/deploy" "$tmp/origin/scripts"
cp -R deploy/lib "$tmp/origin/deploy/"
cp scripts/deploy-staging.sh scripts/deploy.sh "$tmp/origin/scripts/"
sed 's|^cd /opt/soulpilates$|cd "$(dirname "$0")/.."|' scripts/deploy-prod.sh > "$tmp/origin/scripts/deploy-prod.sh"
chmod +x "$tmp/origin/scripts/deploy-prod.sh"
printf '*.env\n' > "$tmp/origin/.gitignore"
git -C "$tmp/origin" add .
git -C "$tmp/origin" -c user.name=Test -c user.email=test@example.org commit -qm initial
git -C "$tmp/origin" branch develop
git -C "$tmp/origin" branch feature/test
git clone -q "$tmp/origin" "$tmp/app"
cp prod.env.sample "$tmp/app/prod.env"
cp staging.env.sample "$tmp/app/staging.env"
# Run the exact forced command against the temporary checkout and fake tools.
sed -e 's|^cd /opt/soulpilates-staging$|cd "$TEST_CHECKOUT"|' \
    -e 's|^export PATH=.*|export GIT_TERMINAL_PROMPT=0|' deploy/staging-ssh > "$tmp/forced"
export TEST_CHECKOUT="$tmp/app"
cd "$tmp/app"
export LOG="$tmp/log"
mkdir "$tmp/bin"
export PATH="$tmp/bin:$PATH"
cat > "$tmp/bin/docker" <<'MOCK'
#!/bin/sh
echo "$* ${IMAGE_TAG:-}" >> "$LOG"
case "$*" in *" pull "*) exit "${PULL_EXIT:-0}";; esac
exit "${BUILD_EXIT:-0}"
MOCK
cat > "$tmp/bin/curl" <<'MOCK'
#!/bin/sh
case "$*" in
  */api/settings) echo "${STATUS:-401}" ;;
  *) echo 200 ;;
esac
MOCK
printf '#!/bin/sh\nexit 0\n' > "$tmp/bin/sleep"
chmod +x "$tmp/bin/"*
expect_failure() {
  if "$@" > "$tmp/error" 2>&1; then echo "Unexpected success: $*" >&2; exit 1; fi
  if grep -q 'deployed:' "$tmp/error"; then exit 1; fi
}
for target in backend frontend both; do
  : > "$LOG"
  scripts/deploy-prod.sh "$target"
  services=$target
  if [[ $target == both ]]; then services='backend frontend'; fi
  grep -q "up -d --no-deps --force-recreate $services " "$LOG"
  [[ $(grep -c '^build ' "$LOG") == $(wc -w <<< "$services" | tr -d ' ') ]]
done
STATUS=500 expect_failure scripts/deploy-prod.sh backend
grep -q 'expected 401' "$tmp/error"
: > "$LOG"
BUILD_EXIT=1 expect_failure scripts/deploy-prod.sh both
if grep -q ' up ' "$LOG"; then exit 1; fi
expect_failure scripts/deploy-staging.sh
mv prod.env "$tmp/"
: > "$LOG"
expect_failure scripts/deploy-staging.sh missing
[[ ! -s $LOG ]]
scripts/deploy-staging.sh
[[ $(git branch --show-current) == develop ]]
scripts/deploy-staging.sh feature/test
sha=$(git rev-parse HEAD)
grep -q "docker-compose.ghcr.yml pull backend frontend staging-$sha$" "$LOG"
grep -q "docker-compose.ghcr.yml up -d staging-$sha$" "$LOG"
if grep -q '^build ' "$LOG"; then exit 1; fi
: > "$LOG"
PULL_EXIT=1 expect_failure scripts/deploy-staging.sh
grep -q ' pull ' "$LOG"
if grep -q ' up ' "$LOG"; then exit 1; fi
: > "$LOG"
expect_failure scripts/deploy-staging.sh --version latest
[[ ! -s $LOG ]]
old=0123456789012345678901234567890123456789
scripts/deploy-staging.sh --version "$old"
grep -q "up -d staging-$old$" "$LOG"
cp "$tmp/prod.env" prod.env
expect_failure scripts/deploy.sh
expect_failure scripts/deploy-prod.sh --version staging
scripts/deploy-prod.sh --ghcr
grep -q "pull backend frontend production-$sha$" "$LOG"
scripts/deploy-prod.sh --version "$old"
grep -q "up -d --no-deps --force-recreate backend frontend production-$old$" "$LOG"
mv prod.env "$tmp/"
: > "$LOG"
cp staging.env "$tmp/valid.env"
cp "$tmp/prod.env" staging.env
expect_failure scripts/deploy-staging.sh
grep -q 'Expected PUBLIC_API_URL' "$tmp/error"
[[ ! -s $LOG ]]
mv "$tmp/valid.env" staging.env
# macOS has no flock. On the Linux runner use util-linux and test contention.
if ! command -v flock >/dev/null; then
  printf '#!/bin/sh\nexit 0\n' > "$tmp/bin/flock"
  chmod +x "$tmp/bin/flock"
else
  (exec 8>.git/staging-deploy.lock; flock 8
   SSH_ORIGINAL_COMMAND="deploy-staging $sha" expect_failure bash "$tmp/forced")
  grep -q 'already running' "$tmp/error"
fi
SSH_ORIGINAL_COMMAND="deploy-staging $sha; true" expect_failure bash "$tmp/forced"
SSH_ORIGINAL_COMMAND="deploy-production $sha" expect_failure bash "$tmp/forced"
SSH_ORIGINAL_COMMAND="deploy-staging $old" expect_failure bash "$tmp/forced"
grep -q 'superseded' "$tmp/error"
touch .git/pause-staging-deploy
SSH_ORIGINAL_COMMAND="deploy-staging $sha" expect_failure bash "$tmp/forced"
rm .git/pause-staging-deploy
[[ ! -s $LOG ]]
git -C "$tmp/origin" switch -q develop
git -C "$tmp/origin" -c user.name=Test -c user.email=test@example.org commit -qm next --allow-empty
next=$(git -C "$tmp/origin" rev-parse HEAD)
SSH_ORIGINAL_COMMAND="deploy-staging $sha" expect_failure bash "$tmp/forced"
[[ ! -s $LOG ]]
SSH_ORIGINAL_COMMAND="deploy-staging $next" bash "$tmp/forced"
[[ $(git rev-parse HEAD) == "$next" ]]
grep -q "pull backend frontend staging-$next$" "$LOG"
grep -q "up -d staging-$next$" "$LOG"
STATUS=500 SSH_ORIGINAL_COMMAND="deploy-staging $next" expect_failure bash "$tmp/forced"
grep -q 'expected 401' "$tmp/error"
: > "$LOG"
touch untracked.txt
SSH_ORIGINAL_COMMAND="deploy-staging $next" expect_failure bash "$tmp/forced"
expect_failure scripts/deploy-staging.sh
[[ ! -s $LOG ]]
echo 'Release checks passed.'
