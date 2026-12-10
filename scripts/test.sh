#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

group="${1:-}"
case "$group" in
  unit|integration|e2e) ;;
  *) echo "Usage: ./scripts/test.sh {unit|integration|e2e}" >&2; exit 2 ;;
esac

if ! command -v docker >/dev/null || ! docker info >/dev/null 2>&1 || ! docker compose version >/dev/null 2>&1; then
  echo "${group}: NOT RUN — Docker with Compose must be installed and running." >&2
  exit 1
fi

# Explicit env file prevents an unrelated local .env (including PGPASSWORD) being read.
project="ttp-tests-$(date +%s)-$$"
compose=(docker compose --env-file /dev/null -p "$project" -f docker-compose.test.yml)
cleanup() {
  result=$?
  trap - EXIT
  if [ "$result" -ne 0 ]; then
    "${compose[@]}" logs --no-color --tail=60 >&2 || true
    echo "${group}: FAILED or NOT RUN (exit ${result}); see output above." >&2
  fi
  "${compose[@]}" down --volumes --remove-orphans >/dev/null 2>&1 || true
  exit "$result"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

if [ "$group" = unit ]; then
  "${compose[@]}" run --build --rm --no-deps backend-tests --filter Category=Unit
else
  # Compose checks DB, model, both APIs and the real frontend, not just container startup.
  "${compose[@]}" up --build --wait --wait-timeout 180 api api-fallback frontend
  if [ "$group" = integration ]; then
    "${compose[@]}" run --build --rm --no-deps backend-tests --filter Category=Integration
  else
    "${compose[@]}" run --build --rm --no-deps e2e
  fi
fi
