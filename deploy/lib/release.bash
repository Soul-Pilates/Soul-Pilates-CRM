# Shared by the two release entry points. Run in a dedicated VPS checkout.
check_http() {
  local url=$1 expected=$2 code attempt
  for attempt in {1..15}; do
    if code=$(curl -sS --connect-timeout 2 --max-time 5 -o /dev/null -w '%{http_code}' "$url") &&
       [[ $code == "$expected" ]]; then
      echo "$url → $code"
      return 0
    fi
    sleep 2
  done
  echo "$url returned ${code:-no response}, expected $expected. Check container logs." >&2
  return 1
}

release() {
  local env=$1 branch=$2 target=$3 mode=$4 version=${5:-} api_url changes expected_origin prefix
  local revision
  local compose=(docker compose -f "docker-compose.$env.yml" --env-file "$env.env")
  local services=("$target")
  [[ $target != both ]] || services=(backend frontend)

  git check-ref-format "refs/heads/$branch"
  [[ $branch != -* && -f $env.env ]] || { echo "Invalid branch or missing $env.env" >&2; return 1; }
  changes=$(git status --porcelain)
  [[ -z $changes ]] || { echo "Release checkout must be clean." >&2; return 1; }
  if [[ -n $version ]]; then
    [[ $mode == ghcr && $version =~ ^[0-9a-f]{40}$ ]] ||
      { echo "Expected a full published commit SHA." >&2; return 1; }
    revision=$version
  else
    git fetch origin "refs/heads/$branch:refs/remotes/origin/$branch"
    if git show-ref --verify --quiet "refs/heads/$branch"; then
      git switch --no-guess "$branch"
    else
      git switch -c "$branch" --track "refs/remotes/origin/$branch"
    fi
    git merge --ff-only "refs/remotes/origin/$branch"
    [[ $(git rev-parse HEAD) == "$(git rev-parse "refs/remotes/origin/$branch")" ]] ||
      { echo "Local commits differ from origin/$branch. Aborting." >&2; return 1; }
    revision=$(git rev-parse HEAD)
  fi

  if [[ $env == prod ]]; then
    prefix=production
    expected_origin=https://soulpilates.com.vn
  else
    prefix=staging
    expected_origin=https://staging.soulpilates.com.vn
  fi
  if [[ $target != backend ]]; then
    api_url=$(sed -n 's/^PUBLIC_API_URL=//p' "$env.env" | tail -1 | tr -d '\r')
    [[ ${api_url%/} == "$expected_origin" ]] ||
      { echo "Expected PUBLIC_API_URL=$expected_origin in $env.env" >&2; return 1; }
  fi
  if [[ $mode == ghcr ]]; then
    export IMAGE_TAG="$prefix-$revision"
    compose+=(-f docker-compose.ghcr.yml)
    echo "Pulling $IMAGE_TAG"
    "${compose[@]}" config -q
    "${compose[@]}" pull backend frontend
  elif [[ $mode == local && $env == prod ]]; then
    "${compose[@]}" config -q
    if [[ $target != frontend ]]; then
      docker build -t soulpilates/backend:latest -f SoulPilates.API/Dockerfile .
    fi
    if [[ $target != backend ]]; then
      docker build --build-arg "PUBLIC_API_URL=$api_url" -t soulpilates/frontend:latest \
        -f SoulPilates.Astro/Dockerfile SoulPilates.Astro
    fi
  else
    echo "Invalid release mode" >&2
    return 1
  fi

  if [[ $env == prod ]]; then
    "${compose[@]}" up -d --no-deps --force-recreate "${services[@]}"
    if [[ $target != frontend ]]; then check_http https://soulpilates.com.vn/api/settings 401; fi
    if [[ $target != backend ]]; then check_http https://soulpilates.com.vn/ 200; fi
  else
    "${compose[@]}" up -d
    check_http http://127.0.0.1:8491/api/settings 401
    check_http http://127.0.0.1:3819/ 200
  fi
  echo "$env deployed: $target at $revision ($mode)"
}
