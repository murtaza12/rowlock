#!/usr/bin/env bash
# Tests action/run.sh with the real rowlock CLI, a real temp git repo and a fake `gh` that stores comments in files.
# Usage: tests/action/run-tests.sh <path-to-rowlock-executable>
set -uo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
run_sh="$here/../../action/run.sh"
rowlock_exe="${1:?pass the path to the rowlock executable}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0

# ---------- fake tools on PATH ----------
mkdir -p "$work/bin" "$work/gh/comments"
cat > "$work/bin/rowlock" <<EOF
#!/usr/bin/env bash
exec "$rowlock_exe" "\$@"
EOF
cat > "$work/bin/gh" <<'EOF'
#!/usr/bin/env bash
# Minimal fake of `gh api` for the calls run.sh makes. Comments live in $FAKE_GH/comments/<id>.
method=GET; path=""; body=""
shift # "api"
while [ $# -gt 0 ]; do
  case "$1" in
    -X) method="$2"; shift 2 ;;
    -F) body="${2#body=@}"; shift 2 ;;
    --jq) shift 2 ;;      # the real filter is: .[] | select(.body | startswith(marker)) | .id
    --paginate) shift ;;
    *) path="$1"; shift ;;
  esac
done
echo "$method $path" >> "$FAKE_GH/calls"
case "$method" in
  GET)
    [ -n "${FAKE_GH_FAIL_READ:-}" ] && { echo "HTTP 403" >&2; exit 1; }
    for f in $(ls "$FAKE_GH/comments" | sort -n); do
      head -c 16 "$FAKE_GH/comments/$f" | grep -q '^<!-- rowlock -->' && echo "$f"
    done ;;
  POST)
    [ -n "${FAKE_GH_FAIL_WRITE:-}" ] && { echo "HTTP 403: Resource not accessible by integration" >&2; exit 1; }
    id=$(( $(ls "$FAKE_GH/comments" | wc -l) + 100 ))
    cp "$body" "$FAKE_GH/comments/$id" ;;
  PATCH)
    [ -n "${FAKE_GH_FAIL_WRITE:-}" ] && { echo "HTTP 403: Resource not accessible by integration" >&2; exit 1; }
    cp "$body" "$FAKE_GH/comments/${path##*/}" ;;
esac
exit 0
EOF
chmod +x "$work/bin/rowlock" "$work/bin/gh"
export PATH="$work/bin:$PATH" FAKE_GH="$work/gh"

# ---------- a repo where two branches add migrations at the same time ----------
repo="$work/repo"
g() { git -C "$repo" -c user.name=T -c user.email=t@example.com -c commit.gpgsign=false -c core.autocrlf=false "$@" > /dev/null 2>&1; }
mig() {
  local id="$1" cls="${1#*_}" d="$repo/src/Orders.Api/Migrations"
  mkdir -p "$d"
  printf 'partial class %s : Migration\n{\n    protected override void Up(MigrationBuilder migrationBuilder)\n    {\n%s\n    }\n}\n' "$cls" "${2:-}" > "$d/$id.cs"
  printf '[DbContext(typeof(AppDbContext))]\n[Migration("%s")]\npartial class %s { }\n' "$id" "$cls" > "$d/$id.Designer.cs"
  [ -f "$d/AppDbContextModelSnapshot.cs" ] || printf '[DbContext(typeof(AppDbContext))]\npartial class AppDbContextModelSnapshot : ModelSnapshot\n{\n}\n' > "$d/AppDbContextModelSnapshot.cs"
  echo "// after $id" >> "$d/AppDbContextModelSnapshot.cs"
}
mkdir -p "$repo"; g init -q -b main
mig 20261002101500_InitialCreate; g add -A; g commit -q -m "Initial (#1)"
g checkout -q -b feature/invoices
mig 20261120110000_AddInvoices '        migrationBuilder.CreateIndex(name: "IX_Orders_Status", table: "Orders", column: "Status");'
g add -A; g commit -q -m "Add invoices"
g checkout -q main; mig 20261122090000_AddOrderStatus; g add -A; g commit -q -m "Add order status (#42)"
g checkout -q feature/invoices

# ---------- helpers ----------
run_action() { # extra env as args, e.g. RL_FAIL_ON=outdated
  : > "$FAKE_GH/calls"
  (cd "$repo" && env GITHUB_OUTPUT="$work/out" GITHUB_STEP_SUMMARY="$work/summary" RUNNER_TEMP="$work" \
     RL_BASE=main RL_PROJECT=src/Orders.Api RL_PROVIDER=postgres RL_PR_NUMBER=7 RL_REPO=acme/orders "$@" \
     bash "$run_sh" > "$work/log" 2>&1)
  echo $?
}
check() { # description, condition
  if eval "$2"; then echo "  ok   $1"; else echo "  FAIL $1"; failures=$((failures + 1)); echo "---- log:"; cat "$work/log"; fi
}
calls() { tr '\n' ';' < "$FAKE_GH/calls"; }
rl_id() { grep -l '^<!-- rowlock -->' "$FAKE_GH"/comments/* 2>/dev/null | head -1 | xargs -r basename; }
count_rowlock_comments() { grep -l '^<!-- rowlock -->' "$FAKE_GH"/comments/* 2>/dev/null | wc -l | tr -d ' '; }

# Someone else's comment on the PR must never be touched.
echo "LGTM, but see <!-- rowlock --> below" > "$FAKE_GH/comments/1"

echo "1. Colliding PR: one comment is posted, fail-on fails the job"
code=$(run_action RL_FAIL_ON=outdated)
check "exit code 1" '[ "$code" = 1 ]'
check "one POST" '[ "$(calls)" = "GET repos/acme/orders/issues/7/comments;POST repos/acme/orders/issues/7/comments;" ]'
check "one RowLock comment" '[ "$(count_rowlock_comments)" = 1 ]'
check "comment names the newer migration and PR" 'grep -q "20261122090000_AddOrderStatus (#42)" "$FAKE_GH/comments/$(rl_id)"'
check "lock rules ran (postgres index blocks)" 'grep -q "Blocks: Creating index IX_Orders_Status" "$FAKE_GH/comments/$(rl_id)"'
check "report in job summary" 'grep -q "Outdated migration" "$work/summary"'
check "other comment untouched" '[ "$(cat "$FAKE_GH/comments/1")" = "LGTM, but see <!-- rowlock --> below" ]'

echo "2. Re-run: the same comment is edited, no new one"
code=$(run_action)
check "exit code 0 without fail-on" '[ "$code" = 0 ]'
check "PATCH, no POST" '[ "$(calls)" = "GET repos/acme/orders/issues/7/comments;PATCH repos/acme/orders/issues/comments/$(rl_id);" ]'
check "still one RowLock comment" '[ "$(count_rowlock_comments)" = 1 ]'

echo "3. Fixed PR: the existing comment turns clean even with comment-when-clean off"
# The fix RowLock suggests: start again from main and regenerate the migration.
g checkout -q -f main; g branch -q -D feature/invoices; g checkout -q -b feature/invoices
mig 20261129100000_AddInvoices; g add -A; g commit -q -m "Add invoices (regenerated)"
code=$(run_action RL_COMMENT_WHEN_CLEAN=false RL_LOCK_RULES=false)
check "exit code 0" '[ "$code" = 0 ]'
check "PATCH" 'calls | grep -q "PATCH repos/acme/orders/issues/comments/$(rl_id)"'
check "comment says clean" 'grep -q "^\*\*No migration conflicts found\.\*\*" "$FAKE_GH/comments/$(rl_id)"'
check "clean output" 'grep -q "clean=true" "$work/out"'

echo "4. Clean PR with no previous comment and comment-when-clean off: nothing is posted"
rm "$FAKE_GH/comments/$(rl_id)"
code=$(run_action RL_COMMENT_WHEN_CLEAN=false RL_LOCK_RULES=false)
check "only the GET" '[ "$(calls)" = "GET repos/acme/orders/issues/7/comments;" ]'
check "no RowLock comment" '[ "$(count_rowlock_comments)" = 0 ]'

echo "5. Fork PR (read-only token): warning, the job keeps rowlock's exit code"
g checkout -q main; mig 20261130090000_AddRefunds; g add -A; g commit -q -m "Add refunds (#43)"; g checkout -q feature/invoices
code=$(run_action FAKE_GH_FAIL_WRITE=1 RL_FAIL_ON=outdated)
check "exit code 1 (from fail-on, not from the comment)" '[ "$code" = 1 ]'
check "warning about forks" 'grep -q "forks get a read-only token" "$work/log"'
check "report still in job summary" 'grep -q "AddRefunds (#43)" "$work/summary"'

echo "6. Not a pull request: no comment, report in summary"
code=$(run_action RL_PR_NUMBER=)
check "exit code 0" '[ "$code" = 0 ]'
check "no API calls" '[ ! -s "$FAKE_GH/calls" ]'

echo "7. No base and not a PR: clear error, exit 2"
code=$(run_action RL_BASE= RL_BASE_REF=)
check "exit code 2" '[ "$code" = 2 ]'
check "says what to set" 'grep -q "set the base input" "$work/log"'

echo "8. Lock rules on but no provider and no rowlock.json: warning, check still runs"
code=$(run_action RL_PROVIDER=)
check "exit code 0" '[ "$code" = 0 ]'
check "warning" 'grep -q "Lock rules skipped" "$work/log"'

echo "9. rowlock usage error (bad fail-on): exit 2, no comment"
code=$(run_action RL_FAIL_ON=everything)
check "exit code 2" '[ "$code" = 2 ]'
check "no API calls" '[ ! -s "$FAKE_GH/calls" ]'

echo
if [ "$failures" -eq 0 ]; then echo "All action tests passed."; else echo "$failures check(s) failed."; exit 1; fi
