#!/usr/bin/env bash
# Operates the Allstats server on the EC2 instance (Docs/AWS.md). Installed as /usr/local/bin/allstats; run with sudo.
#   allstats up [service...]    build and start (everything, or only the services named, e.g. "allstats up mongo")
#   allstats update [ref]       check out a branch or tag (default: the current branch, updated) and restart
#   allstats ps                 containers and their health
#   allstats logs <service>     follow one service's log (mongo, worker, mcp, caddy)
#   allstats check              the MCP answers through HTTPS (401 without a token is the expected answer)
#   allstats down               stop everything (the database stays on the data volume)
set -euo pipefail

BASE=/opt/allstats
SRC="$BASE/src"
CONFIG="$BASE/config"
ENV_FILE="$CONFIG/.env"

if [ "$(id -u)" -ne 0 ]; then
  echo "Run with sudo." >&2
  exit 1
fi

compose() {
  docker compose --project-directory "$SRC" --env-file "$ENV_FILE" \
    -f "$SRC/compose.yaml" -f "$SRC/compose.mcp.yaml" -f "$SRC/compose.worker.yaml" -f "$SRC/compose.cloud.yaml" "$@"
}

prepare() {
  chmod 600 "$ENV_FILE"
  local settings
  settings=$(sed -n 's/^ALLSTATS_SETTINGS_FILE=//p' "$ENV_FILE")
  if [ -z "$settings" ] || [ ! -f "$settings" ]; then
    echo "ALLSTATS_SETTINGS_FILE in $ENV_FILE must name the worker's settings.json (Docs/AWS.md)." >&2
    exit 1
  fi
  # Read only, by the containers' user (APP_UID of the .NET images) and nobody else.
  chown 1654:1654 "$settings"
  chmod 400 "$settings"
}

command=${1:-}
[ $# -gt 0 ] && shift
case "$command" in
  up)
    prepare
    compose up -d --build --remove-orphans "$@"
    ;;
  update)
    prepare
    git -C "$SRC" fetch --tags origin
    if [ $# -gt 0 ]; then
      git -C "$SRC" checkout "$1"
    fi
    if git -C "$SRC" symbolic-ref -q HEAD >/dev/null; then
      git -C "$SRC" merge --ff-only "@{upstream}"
    fi
    compose up -d --build --remove-orphans
    docker image prune -f >/dev/null
    git -C "$SRC" log -1 --format='Running %h %s'
    ;;
  ps)
    compose ps
    ;;
  logs)
    compose logs --tail 200 -f "${1:?Name a service: mongo, worker, mcp or caddy}"
    ;;
  check)
    host=$(sed -n 's/^ALLSTATS_MCP_HOST=//p' "$ENV_FILE")
    code=$(curl -s -o /dev/null -w '%{http_code}' --resolve "$host:443:127.0.0.1" -X POST "https://$host/mcp")
    if [ "$code" = "401" ]; then
      echo "OK: https://$host/mcp answers and asks for the token."
    else
      echo "Unexpected HTTP $code from https://$host/mcp (see: allstats logs caddy, allstats logs mcp)." >&2
      exit 1
    fi
    ;;
  down)
    compose down
    ;;
  *)
    sed -n '2,8p' "$0" | sed 's/^# \{0,1\}//'
    exit 1
    ;;
esac
