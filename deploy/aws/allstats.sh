#!/usr/bin/env bash
# Operates the Allstats server on the EC2 instance (Docs/AWS.md). Installed as /usr/local/bin/allstats; run with sudo.
#   allstats up [service...]    create or update the services' MongoDB users, then build and start (everything, or only
#                               the services named, e.g. "allstats up mcp")
#   allstats update <commit>    check out a reviewed commit, named by its full SHA, and restart
#   allstats ps                 containers and their health
#   allstats logs <service>     follow one service's log (mongo, worker, mcp, caddy)
#   allstats check              the MCP answers through HTTPS (401 without a token is the expected answer)
#   allstats check-token        asks for an MCP token (not shown) and says whether the server accepts it
#   allstats down               stop everything (the database stays on the data volume)
set -euo pipefail

BASE=/opt/allstats
SRC="$BASE/src"
CONFIG="$BASE/config"
ENV_FILE="$CONFIG/.env"
USAGE_LINES='2,10p'

if [ "$(id -u)" -ne 0 ]; then
  echo "Run with sudo." >&2
  exit 1
fi

compose() {
  docker compose --project-directory "$SRC" --env-file "$ENV_FILE" \
    -f "$SRC/compose.yaml" -f "$SRC/compose.mcp.yaml" -f "$SRC/compose.worker.yaml" -f "$SRC/compose.cloud.yaml" "$@"
}

# The value of one variable of the .env (the last one wins, as in docker compose).
env_value() {
  sed -n "s/^$1=//p" "$ENV_FILE" | tail -n 1
}

prepare() {
  chmod 600 "$ENV_FILE"
  local settings name value database in_settings
  settings=$(env_value ALLSTATS_SETTINGS_FILE)
  if [ -z "$settings" ] || [ ! -f "$settings" ]; then
    echo "ALLSTATS_SETTINGS_FILE in $ENV_FILE must name the worker's settings.json (Docs/AWS.md)." >&2
    exit 1
  fi
  # The passwords go into connection strings, and nobody types them: random letters, digits, - and _ only.
  for name in ALLSTATS_MONGO_PASSWORD ALLSTATS_WORKER_MONGO_PASSWORD ALLSTATS_MCP_MONGO_PASSWORD ALLSTATS_APP_MONGO_PASSWORD; do
    value=$(env_value "$name")
    if ! [[ "$value" =~ ^[A-Za-z0-9_-]{24,}$ ]]; then
      echo "$name in $ENV_FILE must be a random password of 24 or more letters, digits, - or _ (Docs/AWS.md)." >&2
      exit 1
    fi
  done
  # The services' users reach only this database, so the worker's settings must name the same one.
  database=$(env_value ALLSTATS_DATABASE)
  in_settings=$(python3 -I -c 'import json, sys; print(json.load(open(sys.argv[1], encoding="utf-8-sig")).get("databaseName") or "")' "$settings")
  if [ "${in_settings:-allstats}" != "${database:-allstats}" ]; then
    echo "databaseName in $settings and ALLSTATS_DATABASE in $ENV_FILE must name the same database." >&2
    exit 1
  fi
  # Read only, by the containers' user (APP_UID of the .NET images) and nobody else.
  chown 1654:1654 "$settings"
  chmod 400 "$settings"
}

# Creates or updates the services' MongoDB users, as root, from inside the mongo container: the passwords come from its
# environment (compose.cloud.yaml), so none of them is on a command line. The worker reads and writes the app's
# database, the MCP server only reads it, and the PC's app (through Tailscale) reads and writes it and its demo copy.
USERS_SCRIPT=$(cat <<'JS'
const env = process.env;
const admin = db.getSiblingDB('admin');
admin.auth(env.MONGO_INITDB_ROOT_USERNAME, env.MONGO_INITDB_ROOT_PASSWORD);
const database = env.ALLSTATS_DATABASE;
const users = [
  ['allstats-worker', env.ALLSTATS_WORKER_MONGO_PASSWORD, [{ role: 'readWrite', db: database }]],
  ['allstats-mcp', env.ALLSTATS_MCP_MONGO_PASSWORD, [{ role: 'read', db: database }]],
  ['allstats-app', env.ALLSTATS_APP_MONGO_PASSWORD, [{ role: 'readWrite', db: database }, { role: 'readWrite', db: database + '_demo' }]],
];
for (const [user, pwd, roles] of users) {
  if (!database || !pwd) {
    throw new Error('The database name or the password of ' + user + ' is missing.');
  }
  if (admin.getUser(user)) {
    admin.updateUser(user, { pwd: pwd, roles: roles });
  } else {
    admin.createUser({ user: user, pwd: pwd, roles: roles });
  }
  print(user + ': ' + roles.map((r) => r.role + ' on ' + r.db).join(', '));
}
JS
)

start() {
  compose up -d --wait --wait-timeout 300 mongo
  compose exec -T mongo mongosh --quiet --norc --eval "$USERS_SCRIPT"
  compose up -d --build --remove-orphans "$@"
}

command=${1:-}
[ $# -gt 0 ] && shift
case "$command" in
  up)
    prepare
    start "$@"
    ;;
  update)
    commit=${1:-}
    if ! [[ "$commit" =~ ^[0-9a-f]{40}$ ]]; then
      echo "Name the reviewed commit by its full SHA: allstats update <40 hex characters> (Docs/AWS.md)." >&2
      exit 1
    fi
    git -C "$SRC" fetch --quiet origin
    git -C "$SRC" -c advice.detachedHead=false checkout --quiet --detach "$commit"
    if [ "$(git -C "$SRC" rev-parse HEAD)" != "$commit" ]; then
      echo "The checkout is not $commit." >&2
      exit 1
    fi
    prepare
    start
    docker image prune -f >/dev/null
    git -C "$SRC" log -1 --format='Running %H %s'
    ;;
  ps)
    compose ps
    ;;
  logs)
    compose logs --tail 200 -f "${1:?Name a service: mongo, worker, mcp or caddy}"
    ;;
  check)
    host=$(env_value ALLSTATS_MCP_HOST)
    code=$(curl -s -o /dev/null -w '%{http_code}' --resolve "$host:443:127.0.0.1" -X POST "https://$host/mcp")
    if [ "$code" = "401" ]; then
      echo "OK: https://$host/mcp answers and asks for the token."
    else
      echo "Unexpected HTTP $code from https://$host/mcp (see: allstats logs caddy, allstats logs mcp)." >&2
      exit 1
    fi
    ;;
  check-token)
    host=$(env_value ALLSTATS_MCP_HOST)
    read -rsp "MCP token (not shown): " token
    echo
    # The header goes to curl on its standard input (printf is a shell builtin): the token is never on a command line.
    code=$(printf 'Authorization: Bearer %s\n' "$token" | curl -s -o /dev/null -w '%{http_code}' \
      --resolve "$host:443:127.0.0.1" -H @- -H 'Content-Type: application/json' \
      -H 'Accept: application/json, text/event-stream' \
      --data '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' "https://$host/mcp")
    unset token
    case "$code" in
      200) echo "Accepted: the server takes this token." ;;
      401) echo "Refused: the server does not take this token." >&2; exit 1 ;;
      *) echo "Unexpected HTTP $code from https://$host/mcp (see: allstats logs mcp)." >&2; exit 1 ;;
    esac
    ;;
  down)
    compose down
    ;;
  *)
    sed -n "$USAGE_LINES" "$0" | sed 's/^# \{0,1\}//'
    exit 1
    ;;
esac
