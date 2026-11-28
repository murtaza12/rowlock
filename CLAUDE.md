# RowLock — build brief

> **Current milestone: v0.2.** v0.1 (status, pr-check, GitHub Action, demo) is done. Read `docs/brief-v0.2.md` for the v0.2 scope: a multi-context bug fix, snapshot export/compare, and Azure DevOps PR comments.

You are helping Muhammad Murtaza (senior .NET engineer, 6 years of C#, EF Core, SQL Server, PostgreSQL, Azure) build the first real version of **RowLock**.

RowLock keeps EF Core migrations in sync across a team and across environments. The landing page (rowlock.dev) is done and approved. This repo builds the **free, open-source version** people can install and try on launch day:

1. **`rowlock status`**: a .NET global tool that shows which migrations each environment (dev, staging, UAT, prod) has applied, compared with the code.
2. **`rowlock pr-check` + a GitHub Action**: comments on a pull request when its migrations collide with `main`, or will lock a table.

Timebox: **two weekends**. Weekend 1 = `status`. Weekend 2 = `pr-check` + Action + demo. Keep scope tight; anything not listed here is out of scope.

---

## Why it exists (context for trade-offs)

Two real incidents from the founder:
- **Inside the team:** several developers added migrations on their own branches at the same time. Git merged the model snapshot without complaint, nobody noticed until migrations failed on each other's machines, and getting everyone back in sync meant comparing migration histories by hand.
- **Across environments:** dev, staging, UAT and prod each ended up on a different set of migrations. Nobody knew what an environment had applied until a deployment failed.

Target user: tech leads and senior devs on .NET teams with 2+ developers and 2+ environments. They are sceptical of tools; **correctness and zero false alarms matter more than features.**

---

## Non-goals (do not build)

- Hosted dashboard, accounts, GitHub App, billing, telemetry by default
- Applying, generating or editing migrations. RowLock **only reads**.
- Azure DevOps, GitLab, EF6 (later)
- Any AI/LLM calls

---

## Hard rules

- **Read-only.** The only database query is `SELECT [MigrationId] FROM <history table>`. No other statements, ever.
- **Never print or log connection strings.** Mask them in errors (show server/database name only).
- Connection strings come from **environment variables or CLI flags**, never stored in config files.
- Results must match the website's Environment Compare exactly (see "Comparison rules" and the parity test).
- No surprises in CI: deterministic output, documented exit codes.

---

## Tech choices

- .NET 8 SDK, `net8.0` target, `<RollForward>Major</RollForward>` so the tool runs on 8/9/10.
- C# 12, `<Nullable>enable</Nullable>`, file-scoped namespaces, `TreatWarningsAsErrors`.
- CLI: `System.CommandLine` (or `Spectre.Console.Cli` if simpler) + `Spectre.Console` for tables.
- DB: `Microsoft.Data.SqlClient`, `Npgsql`. No EF Core runtime dependency in the tool.
- Tests: xUnit, `Testcontainers` (SQL Server + PostgreSQL) for integration tests.
- Packaging: dotnet global tool, `PackageId` = `RowLock` (check NuGet availability first), `ToolCommandName` = `rowlock`.

## Solution layout

```
rowlock/
  src/
    RowLock.Core/          # pure logic: migration discovery, comparison, PR rules, lock rules, report models
    RowLock.Data/          # history readers: SqlServerHistoryReader, PostgresHistoryReader
    RowLock.Cli/           # commands, config, rendering (table/json/markdown)
  tests/
    RowLock.Core.Tests/
    RowLock.Integration.Tests/   # Testcontainers
  action/
    action.yml             # composite GitHub Action
  samples/demo/            # demo EF Core project + docker-compose (weekend 2)
  README.md
```

`RowLock.Core` has no I/O except through interfaces (`IMigrationSource`, `IHistoryReader`, `IGitClient`) so it is fully unit-testable.

---

## Part 1 — `rowlock status` (weekend 1)

### Finding migrations in code
Parse source files; do **not** require a build in v1.
- Scan the project's `Migrations/` folder (configurable) for `*.Designer.cs` files.
- Each contains `[Migration("20261126094500_AddInvoiceDueDate")]` and `[DbContext(typeof(AppDbContext))]`.
- Use Roslyn syntax parsing (`Microsoft.CodeAnalysis.CSharp`) to read those two attributes. Regex is acceptable only as a fallback.
- Support multiple DbContexts: `--context AppDbContext` filters; if more than one context exists and none is given, fail with a clear message listing them.

### Reading environments
- History table defaults to `__EFMigrationsHistory` (schema `dbo` on SQL Server, `public` on PostgreSQL). Both overridable (EF allows custom history tables).
- If the history table doesn't exist, report that environment as "no migrations applied", not as an error.
- Timeout per environment: 15 s. One failing environment must not stop the others; show it as `unreachable` with the masked reason.

### Configuration
Optional `rowlock.json` in the repo (safe to commit; no secrets):
```json
{
  "project": "src/Orders.Api",
  "context": "AppDbContext",
  "migrationsFolder": "Migrations",
  "environments": {
    "dev":     { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_DEV" },
    "staging": { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_STAGING" },
    "uat":     { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_UAT" },
    "prod":    { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_PROD" }
  }
}
```
CLI flags override config:
```
rowlock status
rowlock status --project src/Orders.Api --env dev=sqlserver:ROWLOCK_DEV --env prod=postgres:ROWLOCK_PROD
rowlock status --format json | markdown | table   (default table)
rowlock status --fail-on not-in-code,gap          (for CI; default: never fail)
```
`--env name=provider:ENV_VAR` takes the **name of an environment variable**, not the connection string, so secrets never land in shell history.

### Comparison rules (must match the website exactly)
Let `code` = migration IDs from source, sorted ordinally. For each environment `E` with applied set `A`:
- `latest` = the highest ID that is in both `code` and `A` (empty if none).
- **applied**: in `code` and in `A`.
- **gap**: in `code`, not in `A`, and ID < `latest`.
- **pending** ("behind"): in `code`, not in `A`, and ID > `latest`.
- **not in code**: in `A`, not in `code`.
- **in sync**: no gaps, no pending, nothing not-in-code.

Findings, in this order: not in code → gap → behind → in sync.
- Not in code: `"{E} has {id}"`, body explains it came from another branch, a local experiment or a manual hotfix; commit it or remove it before the next deploy.
- Gap: `"{E} is missing {id}"`, body: E has newer migrations applied but not this one; the next update will apply it on top of a schema it wasn't written for.
- Behind: `"{E} is N migration(s) behind"`, body lists the pending IDs.
- In sync: `"{E} matches your code"`.
Summary line: `"{k} of {n} environments are out of sync with your code"` or `"All {n} environments match your code"`.

### Output
Table view: one row per migration (union of all IDs, sorted), columns `Code | Dev | Staging | …`, cells `yes/missing` (code) and `applied | pending | gap | not in code` (envs), coloured green / amber / orange / red. Findings listed under the table. JSON output has a stable, documented schema. Markdown output matches what the website's "Copy as markdown" produces.

### Exit codes
`0` OK (or drift found without `--fail-on`), `1` drift matched `--fail-on`, `2` usage/config error, `3` every environment unreachable.

### Parity test (required)
Code:
```
20261002101500_InitialCreate
20261018143000_AddCustomers
20261103090000_AddOrders
20261112161500_AddOrderStatus
20261120110000_AddInvoices
20261126094500_AddInvoiceDueDate
```
- Dev = all 6 + `20261125170000_TempIndexTest`
- Staging = first 5
- UAT = 1,2,3,4,6 (missing AddInvoices)
- Prod = first 4 + `20261121083000_HotfixOrderStatusLength`

Expected: summary "4 of 4 environments are out of sync with your code"; findings in order:
1. Not in code: Dev has 20261125170000_TempIndexTest
2. Not in code: Production has 20261121083000_HotfixOrderStatusLength
3. Gap: UAT is missing 20261120110000_AddInvoices
4. Behind: Staging is 1 migration behind (AddInvoiceDueDate)
5. Behind: Production is 2 migrations behind (AddInvoices, AddInvoiceDueDate)

### Weekend 1 done when
- [ ] Unit tests for comparison (including parity test, empty env, env with no history table, multiple contexts)
- [ ] Integration tests read history from real SQL Server and PostgreSQL containers
- [ ] `dotnet pack` produces a tool; `dotnet tool install -g --add-source ./nupkg RowLock` works; `rowlock status` runs against the demo databases
- [ ] README quick start works copy-pasted on a clean machine

---

## Part 2 — `rowlock pr-check` + GitHub Action (weekend 2)

### `rowlock pr-check --base origin/main [--project …] [--context …] [--format markdown]`
Uses git (shell out to `git`; require `fetch-depth: 0` in CI). Compare `HEAD` with `merge-base(base, HEAD)` and with `base`.

Checks:
1. **Outdated migration (team sync).** For each migration added on this branch: if `base` has a newer migration (higher ID) that this branch doesn't contain, the branch's model snapshot was generated without it. Message names the base migration, and the PR number if the commit subject contains `(#123)`. Fix: rebase on base, remove this branch's migration, re-run `dotnet ef migrations add`.
2. **Snapshot touched on both sides.** If `*ModelSnapshot.cs` changed on both the branch and base since the merge-base, warn even if git merged cleanly (EF Core ≤10 snapshots can merge silently and wrongly).
3. **Migration ordering.** A migration added on this branch with an ID lower than the latest migration already on base: warn that environments already past that point will apply it out of order.
4. **Lock risk (optional, `--lock-rules`, provider via `--provider sqlserver|postgres`).** Analyse only `Up()` of migrations added on this branch. Port the website's rules:
   - `AlterColumn` with a real CLR type change → Blocks (table rewrite under lock). Widening a string or making a column nullable → safe. Narrowing a string → Warning. Nullable → NOT NULL → Warning. Unclear → Check.
   - `CreateIndex` → PostgreSQL Blocks (suggest `.IsCreatedConcurrently()`), SQL Server Warning (suggest `.IsCreatedOnline()`, Enterprise/Azure SQL). Unique index: also warn duplicates fail it.
   - `DropColumn` / `DropTable` / `RenameColumn` / `RenameTable` → Breaks deploy (old instances in a rolling deploy).
   - `AddColumn` NOT NULL without default → Blocks; with default → safe on PostgreSQL 11+, Check on SQL Server (edition-dependent).
   - `AddForeignKey` → Warning (validates every row).
   - `DropIndex` → Check (queries may slow down).
   - `migrationBuilder.Sql(...)`: UPDATE/DELETE → Warning; raw CREATE INDEX without CONCURRENTLY/ONLINE → Blocks/Warning; raw ALTER TABLE → Check.
   - Operations on a table created earlier in the same `Up()` → safe ("new table, no rows yet").
   Use Roslyn to find these invocations; don't regex across lines.
5. **Pending model changes (optional, `--check-model`).** Run `dotnet ef migrations has-pending-model-changes` (EF Core 8+) for the project; if it reports changes, say the model changed with no migration. Skip with a note if `dotnet-ef` isn't available.

Output: a Markdown comment starting with the hidden marker `<!-- rowlock -->`, a one-line summary, then findings grouped by check, each with the file, the migration ID, what's wrong and the fix. No findings → a short "No migration conflicts found" comment (or no comment, configurable).

### GitHub Action (`action/action.yml`, composite)
Inputs: `project`, `context`, `base` (default the PR base branch), `provider`, `lock-rules` (default true), `fail-on` (default empty), `dotnet-version` (default 8.0.x).
Steps: `actions/setup-dotnet` → `dotnet tool install -g RowLock` → `rowlock pr-check … --format markdown > rowlock.md` → upsert the PR comment via `gh api` (find an existing comment containing `<!-- rowlock -->` and edit it, else create). Requires `permissions: pull-requests: write` and checkout with `fetch-depth: 0`. Document the minimal workflow YAML in the README.

### Demo (`samples/demo`)
- A small EF Core project (`Orders.Api`, SQL Server provider) whose migrations match the parity test data.
- `docker-compose.yml` with SQL Server databases `dev`, `staging`, `uat`, `prod`, plus a script that applies the parity-test state to each (including the prod "hotfix" row inserted straight into the history table).
- A walkthrough in `samples/demo/README.md` that reproduces: `rowlock status` showing drift, and two branches whose migrations collide, with the PR comment `pr-check` produces.
- This demo is what gets recorded for the 60-second launch video.

### Weekend 2 done when
- [ ] Unit tests for each pr-check rule using in-memory git fixtures (or a temp repo built in the test)
- [ ] The Action works on a real test repo: a colliding PR gets one comment, re-runs edit it instead of adding new ones
- [ ] Demo reproduces both incidents end to end in under 5 minutes from `docker compose up`

---

## Working style

- Small commits with clear messages. Run tests before each commit.
- Ask before adding a dependency not listed here.
- Prefer clear error messages over clever code; every error tells the user what to do next.
- Write README sections as you finish each command; keep them short and copy-pasteable.
- When in doubt about EF Core behaviour, check the docs or test it in the demo; don't guess. A wrong finding costs more than a missing one.
