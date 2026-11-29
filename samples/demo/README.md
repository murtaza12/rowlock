# RowLock demo

Reproduces the two incidents RowLock exists for, with a real EF Core 10 project and real SQL Server databases:

1. **Across environments:** dev, staging, UAT and prod have each applied a different set of migrations, and nobody knows until a deploy fails. `rowlock status` shows it in one table.
2. **Inside the team:** two developers add migrations on their own branches at the same time, and git merges the model snapshot without a conflict. `rowlock pr-check` catches it on the pull request.

About 1 minute end to end once the SQL Server image is downloaded.

## You need

- Docker. The SQL Server image is about 1.5 GB; run `docker compose pull` here once before you record anything. On Apple Silicon, turn on Rosetta in Docker Desktop (the image is x64-only).
- git.
- RowLock: `dotnet tool install -g RowLock`, or from this repo's root: `dotnet pack src/RowLock.Cli -c Release` then `dotnet tool install -g --add-source ./nupkg RowLock`.

Run everything from this folder (`samples/demo`).

## 1. Environments out of sync (`rowlock status`)

Start SQL Server and seed four databases:

```sh
docker compose up -d
docker compose wait seed
```

Point RowLock at them. These are connection strings for the local demo container only:

```powershell
. ./env.ps1        # PowerShell
```

```sh
source ./env.sh    # bash / zsh
```

Then:

```sh
rowlock status
```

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

(Each finding also has a line explaining it and what to do; they're left out here.) The table needs a terminal about 110 columns wide.

How each database got that way (see [db/seed.sh](db/seed.sh)):

| Database | What happened |
|---|---|
| dev | All six migrations, plus a developer's local experiment (`TempIndexTest`) that created an index and was never committed. |
| staging | One deploy behind. |
| uat | `AddInvoiceDueDate` was deployed while `AddInvoices` was still on a long-lived branch. When it lands, it will run on top of a newer schema: a **gap**. |
| prod | Two deploys behind, plus a manual hotfix during an incident (`HotfixOrderStatusLength` widened `Orders.Status`) that exists only in prod. |

The schema changes are real: every migration ran from SQL that `dotnet ef migrations script` generated, and the two extra migrations ran as hand-written SQL.

For CI, exit codes: `rowlock status --fail-on not-in-code,gap` exits `1` here.

## 2. Two branches collide (`rowlock pr-check`)

```powershell
./collide.ps1      # PowerShell
```

```sh
./collide.sh       # bash / zsh
```

It builds a throwaway git repo from this project. Developer A branches off and adds `AddRefunds`. Developer B adds `AddOrderPriority`, and B's PR is squash-merged first as `(#12)`. Then it runs `rowlock pr-check` on A's branch:

```
RowLock found 2 migration issues against main

Outdated migration
  - 20261127100000_AddRefunds was created without 20261128090000_AddOrderPriority from main
    Orders.Api/Migrations/20261127100000_AddRefunds.cs
    main has 20261128090000_AddOrderPriority (#12), which this branch doesn't have. ...
    Fix: Rebase on main, delete this migration's files (...), restore the snapshot from main
    (git checkout main -- Orders.Api/Migrations/AppDbContextModelSnapshot.cs), then run
    dotnet ef migrations add AddRefunds again. ...

Model snapshot changed on both sides
  - AppDbContextModelSnapshot.cs changed on this branch and on main
    ...
```

Git itself sees no problem: `git merge-tree --write-tree main feature/refunds` in that repo reports no conflicts. That is the trap.

The script also writes `pr-comment.md`, the comment the [GitHub Action](../../README.md#github-action) posts on the pull request. On GitHub, the Action edits that one comment on every push, and it switches to "No migration conflicts found" once the branch is fixed.

## Reset

```sh
docker compose down -v
```

Running `docker compose up -d` again re-seeds from scratch.

## 60-second recording

1. *(0:00)* "Four environments. Which migrations does each one have?" `rowlock status`. Pause on the table.
2. *(0:20)* Point at the three colours: UAT's **gap**, Production's **not in code** hotfix, Staging **behind**.
3. *(0:35)* "Two developers, two branches, git merges it cleanly." `./collide.ps1`.
4. *(0:50)* Show `pr-comment.md` rendered (or the real PR): it names the migration, the PR it collided with, and the fix.

### Recorded versions

`status.tape` and `collide.tape` record both parts with [VHS](https://github.com/charmbracelet/vhs) (110×38 terminal, Catppuccin Mocha, PowerShell). They write MP4 and GIF to `media/`. On Windows:

```powershell
winget install charmbracelet.vhs tsl0922.ttyd Gyan.FFmpeg.Essentials
```

Then, from this folder with the databases seeded:

```powershell
vhs status.tape
```

```powershell
vhs collide.tape
```

## How the demo is built

- `Orders.Api/` is a normal EF Core 10 project (`net10.0`, SQL Server). Its migrations were generated with `dotnet ef migrations add` and renamed to the IDs used by RowLock's parity test, so `rowlock status` here shows exactly what the website's Environment Compare shows.
- `collision/` holds the two branches' generated migrations and snapshots.
- `db/NN_*.sql` came from `dotnet ef migrations script --idempotent`, one per migration. `db/dev_temp_index.sql` and `db/prod_hotfix_status_length.sql` are the hand-made changes.
- To rebuild it all (for example on a new EF Core version): `dotnet tool restore`, then `./regenerate.ps1`.
