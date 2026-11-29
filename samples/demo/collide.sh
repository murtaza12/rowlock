#!/usr/bin/env bash
# Reproduces the "two developers add migrations at the same time" incident in a throwaway git repo,
# then runs rowlock pr-check on the branch that is now outdated.
#   ./collide.sh [path]          (uses `rowlock` from PATH; set ROWLOCK_EXE to use another build)
set -euo pipefail
demo="$(cd "$(dirname "$0")" && pwd)"
shown="${1:-${TMPDIR:-/tmp}/rowlock-collision-demo}"   # printed as given
repo="$shown"
rowlock="${ROWLOCK_EXE:-rowlock}"

g() { git -c user.name=Demo -c user.email=demo@example.com -c commit.gpgsign=false -c core.autocrlf=false "$@" > /dev/null; }
overlay() { cp -R "$demo/collision/$1/Orders.Api/." "$repo/Orders.Api/"; }

rm -rf "$repo"
mkdir -p "$repo/Orders.Api"
repo="$(cd "$repo" && pwd)"   # work on the full path: the script cd's into the repo below
cp "$demo"/Orders.Api/*.cs "$demo/Orders.Api/Orders.Api.csproj" "$repo/Orders.Api/"
cp -R "$demo/Orders.Api/Migrations" "$repo/Orders.Api/"
printf 'bin/\nobj/\n' > "$repo/.gitignore"
cd "$repo"

g init -q -b main
g add -A; g commit -q -m "Orders.Api with six migrations"

# Developer A starts a branch and adds a migration...
g checkout -q -b feature/refunds
overlay feature-refunds; g add -A; g commit -q -m "Add refunds"

# ...while developer B adds one too, and B's PR is merged first (squash merge, PR #12).
g checkout -q main; g checkout -q -b team/order-priority
overlay team-order-priority; g add -A; g commit -q -m "Add order priority"
g checkout -q main; g merge -q --squash team/order-priority; g commit -q -m "Add order priority (#12)"

# Developer A opens a PR. Git would merge it without a conflict.
g checkout -q feature/refunds
printf 'Repo: %s (branch feature/refunds, base main)\n\n' "$shown"
printf '> rowlock pr-check --base main --project Orders.Api --lock-rules --provider sqlserver\n\n'
"$rowlock" pr-check --base main --project Orders.Api --lock-rules --provider sqlserver || true
"$rowlock" pr-check --base main --project Orders.Api --lock-rules --provider sqlserver --format markdown > pr-comment.md || true
printf '\nThe PR comment the GitHub Action would post: %s\n' "$shown/pr-comment.md"
