#!/usr/bin/env bash
# Runs rowlock pr-check and creates or edits ONE pull request comment (found by its <!-- rowlock --> marker).
# Inputs arrive as RL_* environment variables (see action.yml). Exit code is rowlock's: 0 OK, 1 fail-on matched, 2 error.
set -uo pipefail

marker='<!-- rowlock -->'
report="${RUNNER_TEMP:-${TMPDIR:-/tmp}}/rowlock.md"
out="${GITHUB_OUTPUT:-/dev/null}"
summary="${GITHUB_STEP_SUMMARY:-/dev/null}"

base="${RL_BASE:-}"
if [ -z "$base" ]; then
  if [ -z "${RL_BASE_REF:-}" ]; then
    echo "::error::RowLock needs the branch this PR merges into. Run on pull_request events, or set the base input (for example base: origin/main)."
    exit 2
  fi
  base="origin/$RL_BASE_REF"
fi

args=(pr-check --base "$base" --format markdown)
# actions/checkout gives a test merge commit on pull_request events; check the PR's own tip instead.
[ -n "${RL_HEAD:-}" ] && args+=(--head "$RL_HEAD")
[ -n "${RL_PROJECT:-}" ] && args+=(--project "$RL_PROJECT")
[ -n "${RL_CONTEXT:-}" ] && args+=(--context "$RL_CONTEXT")
[ -n "${RL_FAIL_ON:-}" ] && args+=(--fail-on "$RL_FAIL_ON")
[ "${RL_CHECK_MODEL:-false}" = "true" ] && args+=(--check-model)
if [ "${RL_LOCK_RULES:-true}" = "true" ]; then
  if [ -n "${RL_PROVIDER:-}" ]; then
    args+=(--lock-rules --provider "$RL_PROVIDER")
  elif [ -f rowlock.json ]; then
    args+=(--lock-rules) # provider comes from rowlock.json
  else
    echo "::warning::Lock rules skipped: set the provider input (sqlserver or postgres) or add a rowlock.json with your environments."
  fi
fi

echo "rowlock ${args[*]}"
rowlock "${args[@]}" > "$report"
code=$?
echo "exit-code=$code" >> "$out"
echo "report=$report" >> "$out"

if [ "$code" -ge 2 ]; then
  echo "::error::rowlock pr-check could not run (exit code $code). The reason is in the log above."
  exit "$code"
fi

cat "$report" >> "$summary"

clean=false
grep -q '^\*\*No migration conflicts found\.\*\*' "$report" && clean=true
echo "clean=$clean" >> "$out"

if [ -z "${RL_PR_NUMBER:-}" ]; then
  echo "::notice::Not a pull request, so no comment was posted. The report is in the job summary."
  exit "$code"
fi

comment_failed() {
  echo "::warning::Couldn't $1 the RowLock PR comment. Pull requests from forks get a read-only token; otherwise check the workflow has 'permissions: pull-requests: write'. The report is in the job summary."
}

if ! ids=$(gh api "repos/$RL_REPO/issues/$RL_PR_NUMBER/comments" --paginate \
    --jq ".[] | select(.body | startswith(\"$marker\")) | .id"); then
  comment_failed "read"
  exit "$code"
fi
existing="${ids%%$'\n'*}"

if [ -n "$existing" ]; then
  # Always edit an existing comment, even when clean, so a fixed PR never shows a stale warning.
  gh api -X PATCH "repos/$RL_REPO/issues/comments/$existing" -F "body=@$report" > /dev/null \
    && echo "Updated RowLock comment $existing." || comment_failed "update"
elif [ "$clean" = "true" ] && [ "${RL_COMMENT_WHEN_CLEAN:-true}" != "true" ]; then
  echo "No findings and comment-when-clean is off, so no comment was posted."
else
  gh api -X POST "repos/$RL_REPO/issues/$RL_PR_NUMBER/comments" -F "body=@$report" > /dev/null \
    && echo "Posted RowLock comment." || comment_failed "post"
fi

exit "$code"
