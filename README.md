# RowLock

See which EF Core migrations each environment (dev, staging, UAT, prod) has applied, compared with your code.

RowLock **only reads**. The only query it ever sends is `SELECT MigrationId FROM` your migration history table. It never applies, generates or edits migrations, and it never prints or stores connection strings.

```
AppDbContext: 6 migration(s) in code

╭────────────────────────────────────────┬─────────┬─────────────┬─────────┬─────────┬─────────────╮
│ Migration                              │ Code    │ Dev         │ Staging │ UAT     │ Production  │
├────────────────────────────────────────┼─────────┼─────────────┼─────────┼─────────┼─────────────┤
│ 20261002101500_InitialCreate           │ yes     │ applied     │ applied │ applied │ applied     │
│ 20261018143000_AddCustomers            │ yes     │ applied     │ applied │ applied │ applied     │
│ 20261103090000_AddOrders               │ yes     │ applied     │ applied │ applied │ applied     │
│ 20261112161500_AddOrderStatus          │ yes     │ applied     │ applied │ applied │ applied     │
│ 20261120110000_AddInvoices             │ yes     │ applied     │ applied │ gap     │ pending     │
│ 20261121083000_HotfixOrderStatusLength │ missing │             │         │         │ not in code │
│ 20261125170000_TempIndexTest           │ missing │ not in code │         │         │             │
│ 20261126094500_AddInvoiceDueDate       │ yes     │ applied     │ pending │ applied │ pending     │
╰────────────────────────────────────────┴─────────┴─────────────┴─────────┴─────────┴─────────────╯

4 of 4 environments are out of sync with your code

● Not in code: Dev has 20261125170000_TempIndexTest
● Not in code: Production has 20261121083000_HotfixOrderStatusLength
● Gap: UAT is missing 20261120110000_AddInvoices
● Behind: Staging is 1 migration behind
● Behind: Production is 2 migrations behind
```

## Quick start

You need the .NET 8 SDK or later (RowLock runs on .NET 8, 9 and 10).

**1. Install**

```sh
dotnet tool install -g RowLock
```

Or build it from this repo:

```sh
dotnet pack src/RowLock.Cli -c Release
dotnet tool install -g --add-source ./nupkg RowLock
```

**2. Put each connection string in an environment variable.** RowLock takes the variable's *name*, so secrets stay out of shell history and config files.

PowerShell:

```powershell
$env:ROWLOCK_DEV  = "Server=localhost;Database=Orders;Integrated Security=True;TrustServerCertificate=True"
$env:ROWLOCK_PROD = "Server=prod-sql;Database=Orders;User Id=rowlock_reader;Password=..."
```

bash / zsh:

```sh
export ROWLOCK_DEV="Server=localhost;Database=Orders;Integrated Security=True;TrustServerCertificate=True"
export ROWLOCK_PROD="Server=prod-sql;Database=Orders;User Id=rowlock_reader;Password=..."
```

**3. Run it from your repo**, pointing at the project that contains your `Migrations` folder:

```sh
rowlock status --project src/Orders.Api --env dev=sqlserver:ROWLOCK_DEV --env prod=sqlserver:ROWLOCK_PROD
```

No build is needed: RowLock reads `[Migration]` and `[DbContext]` from your `*.Designer.cs` files.

**4. Optional: commit a `rowlock.json`** at the repo root so the whole team runs plain `rowlock status`. It holds no secrets.

```json
{
  "project": "src/Orders.Api",
  "context": "AppDbContext",
  "migrationsFolder": "Migrations",
  "environments": {
    "dev":     { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_DEV",     "label": "Dev" },
    "staging": { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_STAGING", "label": "Staging" },
    "uat":     { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_UAT",     "label": "UAT" },
    "prod":    { "provider": "postgres",  "connectionStringEnv": "ROWLOCK_PROD",    "label": "Production" }
  }
}
```

A read-only database login is enough. RowLock needs `SELECT` on the history table and nothing else.

## What the states mean

For each environment, `latest` is the newest migration that is both in your code and applied there.

| State | Meaning |
|---|---|
| `applied` | In your code and applied. |
| `pending` | In your code, not applied, newer than `latest`. The environment is behind. |
| `gap` | In your code, not applied, but **older** than `latest`. The next update will apply it on top of a schema it wasn't written for. |
| `not in code` | Applied, but not in your code: another branch, a local experiment or a manual hotfix. Commit it or remove it before the next deploy. |
| `?` | The environment could not be read (the reason is listed under the table). |

An environment with no history table is reported as "no migrations applied", not as an error.

## `rowlock status` options

| Option | Default | |
|---|---|---|
| `-p, --project <PATH>` | `project` in rowlock.json, else `.` | Folder or `.csproj` with the migrations. |
| `-c, --context <NAME>` | `context` in rowlock.json | Required when the project has migrations for more than one DbContext. |
| `--migrations-folder <PATH>` | `Migrations` | Relative to the project. Searched recursively. |
| `-e, --env <NAME=PROVIDER:ENV_VAR>` | environments in rowlock.json | Repeatable. `PROVIDER` is `sqlserver` or `postgres`. Replaces the environments in rowlock.json. |
| `-f, --format <FORMAT>` | `table` | `table`, `json` or `markdown`. |
| `--fail-on <KINDS>` | never fail | Exit 1 if any are found: `not-in-code`, `gap`, `behind`, `unreachable`, `any` (comma-separated). |
| `--config <PATH>` | search up to the git root | Path to rowlock.json. |
| `--history-schema <NAME>` | `dbo` / `public` | History table schema for every environment. |
| `--history-table <NAME>` | `__EFMigrationsHistory` | History table name for every environment. |

Per-environment `historySchema` and `historyTable` can also be set in rowlock.json. Each environment is read in parallel with a 15-second timeout; one unreachable environment never stops the others.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | OK, or drift found without a matching `--fail-on`. |
| `1` | Drift matched `--fail-on`. |
| `2` | Usage or config error (the message says what to fix). |
| `3` | Every environment was unreachable. |

## In CI

```yaml
- run: dotnet tool install -g RowLock
- run: rowlock status --format markdown --fail-on not-in-code,gap >> "$GITHUB_STEP_SUMMARY"
  env:
    ROWLOCK_STAGING: ${{ secrets.ROWLOCK_STAGING }}
    ROWLOCK_PROD: ${{ secrets.ROWLOCK_PROD }}
```

With `--format json` or `--format markdown`, stdout holds only the report; warnings go to stderr.

## JSON output (`schemaVersion: 1`)

Fields may be added within a schema version; renaming or removing one bumps `schemaVersion`.

```jsonc
{
  "schemaVersion": 1,
  "context": "AppDbContext",
  "summary": "4 of 4 environments are out of sync with your code",
  "outOfSyncCount": 4,
  "environmentCount": 4,
  "code": ["20261002101500_InitialCreate", "..."],          // migration IDs in code, sorted
  "environments": [{
    "name": "prod",                                          // key from rowlock.json / --env
    "label": "Production",
    "provider": "sqlserver",                                 // sqlserver | postgres
    "state": "read",                                         // read | no-history-table | unreachable
    "reason": null,                                          // why it was unreachable (masked)
    "inSync": false,
    "latest": "20261112161500_AddOrderStatus",
    "applied": ["..."], "gaps": [], "pending": ["..."], "notInCode": ["..."],
    "otherContexts": [{ "id": "20261105080000_AddReports", "context": "ReportingDbContext" }]
                                                             // applied rows owned by another DbContext in the code
                                                             // (shared history table): ignored, never a finding
  }],
  "migrations": [{                                           // one per ID in code or any environment (other contexts' IDs excluded)
    "id": "20261120110000_AddInvoices",
    "inCode": true,
    "environments": { "dev": "applied", "uat": "gap", "prod": "pending" }
                                                             // applied | pending | gap | not-in-code | absent | unknown
  }],
  "findings": [{
    "kind": "gap",                                           // not-in-code | gap | behind | in-sync | unreachable
    "environment": "uat",
    "title": "UAT is missing 20261120110000_AddInvoices",
    "body": "...",
    "migrationIds": ["20261120110000_AddInvoices"]
  }],
  "warnings": [{ "file": "Migrations/x.Designer.cs", "message": "..." }]
}
```

## `rowlock pr-check`

Checks the migrations a branch adds against the branch it will merge into. It needs only git (no database, no build):

```sh
rowlock pr-check --base origin/main --project src/Orders.Api
```

It compares `HEAD` with `base` and with their merge-base, and reports:

| Check | `--fail-on` key | What it means |
|---|---|---|
| Outdated migration | `outdated` | `base` gained a migration with a higher ID after you branched. Your migration and snapshot were generated without it. The message names it and its PR number when the commit subject has `(#123)` or is a GitHub merge commit. |
| Model snapshot changed on both sides | `snapshot` | `*ModelSnapshot.cs` changed on your branch and on `base`. Git may merge it cleanly and still get it wrong. |
| Migration order | `order` | Your migration's ID sorts before the newest migration on `base`, so environments already past it would apply yours out of order. |

Each finding names the file and migration, says what's wrong and gives the fix. The usual fix is: rebase, delete your migration's files, take `base`'s snapshot, and run `dotnet ef migrations add` again. Don't use `dotnet ef migrations remove` for this, because after the rebase it removes the newest migration, which isn't yours.

| Option | Default | |
|---|---|---|
| `-b, --base <REF>` | required | Branch the PR merges into, e.g. `origin/main`. |
| `--head <REF>` | `HEAD` | The PR's branch tip. CI often checks out a *test merge* of the branch into base (GitHub: `refs/pull/N/merge`), which already contains base's migrations and would hide the conflicts. When `HEAD` is such a merge (first parent = base), RowLock checks its branch parent automatically and says so; the Action passes the PR head explicitly. |
| `-p, --project`, `-c, --context`, `--migrations-folder`, `--config` | as for `status` | |
| `-f, --format <FORMAT>` | `text` | `text`, `markdown` (a PR comment starting with `<!-- rowlock -->`) or `json`. |
| `--lock-rules` | off | Also check `Up()` of the migrations this branch adds for lock risks (below). |
| `--provider <PROVIDER>` | from rowlock.json | `sqlserver` or `postgres`, for `--lock-rules`. Read from rowlock.json when all environments use one provider. |
| `--check-model` | off | Also run `dotnet ef migrations has-pending-model-changes` (EF Core 8+) to catch model changes that have no migration. It builds the project (as any `dotnet ef` command does) but doesn't connect to a database. If `dotnet-ef` is missing or the build fails, the check is skipped with a note, never reported as a finding. |
| `--startup-project <PATH>` | the `--project` | Startup project for `--check-model`, if it isn't the migrations project. |
| `--fail-on <CHECKS>` | never fail | `outdated`, `snapshot`, `order`, `lock-blocks`, `lock-breaks`, `lock-warning`, `lock-check`, `model`, or `any` (all but `lock-check`). Comma-separated. |
| `--skip-when-clean` | off | Print nothing when there are no findings. |

### Lock rules (`--lock-rules`)

RowLock reads the `migrationBuilder` calls in `Up()` (it doesn't need a build) and rates each risky one **Blocks**, **Breaks deploy**, **Warning** or **Check**. Operations on a table created earlier in the same `Up()` are skipped, because a new table has no rows yet.

| Operation | SQL Server | PostgreSQL |
|---|---|---|
| `AlterColumn`: CLR type change (e.g. `int` → `long`) | Blocks | Blocks |
| `AlterColumn`: wider string, or NOT NULL → nullable | safe | safe |
| `AlterColumn`: shorter string (incl. `max` → `450` when an index is added) | Warning | Warning |
| `AlterColumn`: nullable → NOT NULL | Warning | Warning |
| `AlterColumn`: anything RowLock can't classify | Check | Check |
| `CreateIndex` | Warning, unless `.IsCreatedOnline()` | Blocks, unless `.IsCreatedConcurrently()` |
| `CreateIndex` with `unique: true` | also warns that duplicates make it fail | same |
| `DropColumn`, `DropTable`, `RenameColumn`, `RenameTable` | Breaks deploy | Breaks deploy |
| `AddColumn` NOT NULL, no default | Blocks | Blocks |
| `AddColumn` NOT NULL with a default | Check (edition-dependent) | safe (Check for SQL defaults) |
| `AddForeignKey` | Warning | Warning |
| `DropIndex` | Check | Check |
| `Sql(...)`: `UPDATE` / `DELETE` | Warning | Warning |
| `Sql(...)`: `CREATE INDEX` without `ONLINE = ON` / `CONCURRENTLY` | Warning | Blocks |
| `Sql(...)`: `ALTER TABLE` | Check | Check |

Exit codes are as for `status`: `0` OK, `1` a finding matched `--fail-on`, `2` usage error (including a missing `--base` ref). In CI, check out with `fetch-depth: 0`, otherwise git can't find the merge-base.

### GitHub Action

Add `.github/workflows/rowlock.yml`:

```yaml
name: RowLock
on: pull_request

permissions:
  contents: read
  pull-requests: write

jobs:
  migrations:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0          # RowLock needs the history to find the merge-base
      - uses: murtaza12/rowlock/action@v1
        with:
          project: src/Orders.Api
          provider: sqlserver     # or postgres; enables the lock rules
          fail-on: outdated,snapshot
```

The Action posts **one** comment on the PR and edits it on every push. When the problems are fixed, the comment changes to "No migration conflicts found", so it never goes stale. The report also goes to the job summary.

| Input | Default | |
|---|---|---|
| `project`, `context` | from rowlock.json | As for the CLI. |
| `base` | `origin/<PR base branch>` | |
| `provider` | from rowlock.json | `sqlserver` or `postgres`. Without one, the lock rules are skipped with a warning. |
| `lock-rules` | `true` | |
| `check-model` | `false` | Runs `dotnet ef migrations has-pending-model-changes`; set `dotnet-version` to your project's SDK. |
| `fail-on` | empty (never fail) | As for `--fail-on`. |
| `comment-when-clean` | `true` | `false` posts nothing on a clean PR (an existing comment is still updated). |
| `dotnet-version` | `8.0.x` | |
| `rowlock-version` | latest | Pin a version for fully repeatable runs. |
| `working-directory` | `.` | |

Pull requests from forks get a read-only token, so the Action can't comment there. It prints a warning, and the report is still in the job summary.

## Security

- The only statement sent is `SELECT [MigrationId] FROM [schema].[table]` (SQL Server) or `SELECT "MigrationId" FROM "schema"."table"` (PostgreSQL). Connection pooling and Npgsql type loading are off, so the server sees nothing else. An integration test checks this against PostgreSQL's statement log.
- Connection strings come only from environment variables. rowlock.json refuses `connectionString` or `password` keys, and `--env` refuses a pasted connection string. Neither error prints the secret.
- Errors show the server and database name only.
- No telemetry.

## Building and testing

```sh
dotnet test
```

The integration tests start SQL Server 2022 and PostgreSQL 17 with Testcontainers, so Docker must be running. The first run downloads the images; SQL Server's is large.

## License

[MIT](LICENSE)
