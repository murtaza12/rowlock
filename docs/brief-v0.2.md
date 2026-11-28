# RowLock v0.2 — build brief

Read `CLAUDE.md` first: every rule there still applies (read-only, never print connection strings, small commits, tests before commit, ask before new dependencies). This brief adds the v0.2 scope. Timebox: **two weekends**.

## Why v0.2

A review of v0.1 from a tech lead's point of view found three things that would stop real teams from adopting RowLock:

1. **Nobody can reach every environment from one machine.** Developers rarely have production credentials, and production databases sit behind firewalls or private networks. Today `rowlock status` needs one machine that can connect to all of them, so most teams would see dev and staging but never prod.
2. **Many enterprise .NET teams use Azure DevOps, not GitHub.** For them, `pr-check` has nowhere to post.
3. **A false alarm with multiple DbContexts.** See Part 0.

Order of work: Part 0 (small, first), Part A (weekend 1), Part B (weekend 2), Part C (housekeeping, as time allows).

---

## Part 0 — Bug: other DbContexts' migrations reported as "not in code"

When several DbContexts share one history table (EF Core's default when they use the same database), `status` compares only the selected context's code migrations with **every** row in the table, so the other contexts' migrations show up as "Not in code".

Fix:
- `StatusRunner` already has the full discovery (all contexts). Build the set of migration IDs that belong to **other** contexts in the code.
- Pass it to `MigrationComparer`: applied IDs in that set are neither "applied" nor "not in code". Exclude them from the comparison and the table.
- Keep them visible but quiet: in JSON add `otherContexts: [{ id, context }]` per environment; in table/markdown output add one dim line under the table ("Ignored 3 migrations that belong to ReportingDbContext.") Never a finding.
- IDs in the table that belong to no context in the code are still "Not in code", unchanged.
- Tests: two contexts sharing one table (no false finding), plus a genuine hotfix in the same setup (still flagged).

---

## Part A — Snapshots: `rowlock export` and comparing files (weekend 1)

Goal: each environment's deploy pipeline (which already has that environment's credentials) captures what is applied. Comparing happens anywhere, with no credentials at all.

### A1. `rowlock export`

```
rowlock export --env prod=sqlserver:ROWLOCK_PROD --out rowlock-prod.json
rowlock export --name prod --from-stdin --out rowlock-prod.json      # no DB connection: IDs piped in
```

- `--env` works exactly as in `status` (one environment per run; multiple `--env` → one file per environment, `--out` must then be a folder).
- `--from-stdin` reads migration IDs, one per line, from standard input, for teams where only a DBA or a locked-down job may touch prod: `sqlcmd ... -Q "SELECT MigrationId FROM __EFMigrationsHistory" -h -1 | rowlock export --name prod --from-stdin`. Ignore blank lines, column headers (`MigrationId`), dashes and `(N rows affected)`, using the same tolerance as the website's Environment Compare.
- Exit codes: `0` written, `2` usage error, `3` the environment could not be read (still write nothing; print the masked reason).

### A2. Snapshot file format (`schemaVersion 1`, document it in the README)

```json
{
  "kind": "rowlock-history",
  "schemaVersion": 1,
  "environment": "prod",
  "provider": "sqlserver",
  "historyTable": "dbo.__EFMigrationsHistory",
  "state": "read",
  "capturedAt": "2026-12-01T09:30:00Z",
  "rowlockVersion": "0.2.0",
  "appliedIds": ["20261002101500_InitialCreate", "..."]
}
```

- **No server names, database names, users or connection details**, not even masked. A snapshot file must be safe to upload as a build artifact or paste into a ticket.
- `state` is `read` or `no-history-table` (unreachable environments produce no file).
- `appliedIds` sorted ordinally; LF line endings; same bytes on every OS apart from `capturedAt`.
- Reject unknown `kind`, a newer `schemaVersion`, or malformed IDs with a clear usage error that names the file.

### A3. Comparing snapshots

- `rowlock status --snapshot rowlock-prod.json --snapshot rowlock-uat.json` (repeatable), mixable with `--env` for live environments.
- `rowlock compare <files…>` = `status` with only snapshots and no connections. Accept globs (`rowlock compare artifacts/rowlock-*.json`).
- `rowlock.json`: an environment may have `"snapshot": "artifacts/rowlock-prod.json"` instead of `connectionStringEnv` (exactly one of the two).
- Output shows each snapshot's age: table column header `Production (2 h ago)`, JSON `source: "snapshot"`, `capturedAt`. Live environments get `source: "live"`.
- `--max-age <duration>` (default `7d`): an older snapshot adds a finding kind **Stale** ("Production snapshot is 9 days old. Re-run export in its pipeline.") and is still compared. `--fail-on` accepts `stale`.
- The comparison itself is unchanged: snapshots become `EnvironmentHistory` values and go through `MigrationComparer`.

### A4. Pipeline recipes (README section "Run it in your pipelines")

Write and test three short, copy-pasteable recipes:
1. **GitHub Actions:** each deploy job runs `rowlock export` and uploads the file with `actions/upload-artifact`; a final job downloads them and runs `rowlock compare --format markdown >> $GITHUB_STEP_SUMMARY`.
2. **Azure Pipelines:** same pattern with `PublishPipelineArtifact` / `DownloadPipelineArtifact`.
3. **Deploy gate:** before deploying to prod, `rowlock status --snapshot rowlock-prod.json --fail-on gap,not-in-code` against the code being deployed.

### Weekend 1 done when
- [ ] Part 0 fixed with tests
- [ ] export (live and `--from-stdin`), snapshot validation, `--snapshot`, `compare`, `snapshot` in rowlock.json, `--max-age` / Stale: unit tests for each
- [ ] Round trip: export from a real container DB → compare → identical findings to live `status`
- [ ] Demo updated: `samples/demo` shows export from each container, then `rowlock compare`

---

## Part B — Azure DevOps pull request comments (weekend 2)

Goal: the same `pr-check` comment on Azure Repos pull requests, from an Azure Pipelines PR-validation build.

### B1. Posting from the CLI (works on Windows and Linux agents)
Add `--comment azure-devops` to `rowlock pr-check`. Write the posting code in C# (`HttpClient`, no new dependency), not a shell script, because many Azure agents run Windows.

Inputs come from the standard pipeline variables (read from the environment; never print the token):
- `SYSTEM_ACCESSTOKEN` (must be mapped explicitly in YAML: `env: SYSTEM_ACCESSTOKEN: $(System.AccessToken)`)
- `SYSTEM_COLLECTIONURI`, `SYSTEM_TEAMPROJECT`, `BUILD_REPOSITORY_ID`
- `SYSTEM_PULLREQUEST_PULLREQUESTID`, `SYSTEM_PULLREQUEST_TARGETBRANCH` (`refs/heads/main` → default `--base origin/main`), `SYSTEM_PULLREQUEST_SOURCECOMMITID` (default `--head`, same reason as GitHub: the build checks out a merge commit)

Behaviour (REST API `api-version=7.1`, Pull Request Threads):
- List threads on the PR; find RowLock's thread by its first comment starting with `<!-- rowlock -->`.
- None and findings exist → create a thread (`status: active`) with the markdown report.
- Exists → edit that thread's first comment with the new report. Set the thread `active` when there are findings and `fixed` when clean, so a fixed PR shows a resolved thread, not a stale warning.
- Clean and no thread yet → post nothing by default (`--comment-when-clean` to post).
- Failure to post (403 etc.) never changes the exit code of the check; print a warning that explains the fix: give the project's Build Service identity **Contribute to pull requests** on the repository.
- Check the report renders correctly in Azure DevOps markdown (headings, `<br>`, code spans). Adjust the renderer only via a flavour switch if something differs; keep GitHub output unchanged.

### B2. Pipeline template
Add `azure-pipelines/rowlock-pr-check.yml`, a steps template teams can copy or reference:
- `checkout: self` with `fetchDepth: 0`
- `UseDotNet@2` (8.x), `dotnet tool install -g RowLock` (support a local package source input for testing)
- `rowlock pr-check --comment azure-devops` with parameters for `project`, `context`, `provider`, `lockRules`, `failOn`
- README section "Azure DevOps": add a build validation policy on the target branch that runs this pipeline.

### B3. Tests
- Unit tests with a fake `HttpMessageHandler`: create, update, resolve, clean-with-no-thread, 403 warning, pagination of threads.
- Variable parsing: target branch conversion, missing variables give a clear usage error naming the variable.
- Manual test on a free Azure DevOps organisation; record the steps in `docs/azure-devops-testing.md`.

### Weekend 2 done when
- [ ] A PR in a real Azure Repos test project gets one RowLock thread; re-runs edit it; fixing the branch marks it fixed
- [ ] Works on both `windows-latest` and `ubuntu-latest` Microsoft-hosted agents
- [ ] README and template are copy-paste correct

---

## Part C — Housekeeping (as time allows)

- **GitHub Marketplace:** the Marketplace needs the action's `action.yml` at a repository root. Create a small separate repo `rowlock-action` that contains only the composite action (installs the RowLock tool and runs it), keep `action/` here for development, and document `uses: <owner>/rowlock-action@v1`.
- **Wording:** the CLI's `FindingText` is the source of truth; the website will be updated to match it. Don't change finding wording without updating `FindingText` tests and noting it in the changelog.
- **CHANGELOG.md** and a `v0.2.0` tag; bump `rowlockVersion` in snapshots automatically from the assembly version.

## Out of scope for v0.2
Hosted dashboard, accounts, alerts, Slack/Teams, history over time, GitLab, Bitbucket, Azure DevOps Marketplace extension. These belong to the paid product; v0.2 keeps the snapshot format stable so a future dashboard can ingest the same files.
