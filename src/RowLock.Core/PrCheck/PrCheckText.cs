namespace RowLock.Core.PrCheck;

/// <summary>Every user-facing sentence of pr-check, in one place.</summary>
public static class PrCheckText
{
    public static string Summary(int findings, int added, string baseRef) => findings switch
    {
        0 => "No migration conflicts found",
        1 => $"RowLock found 1 migration issue against {baseRef}",
        _ => $"RowLock found {findings} migration issues against {baseRef}",
    };

    public static string CleanDetail(int added, string baseRef) => added switch
    {
        0 => $"This branch adds no migrations; nothing to compare with {baseRef}.",
        1 => $"Checked 1 migration added on this branch against {baseRef}.",
        _ => $"Checked {added} migrations added on this branch against {baseRef}.",
    };

    public static string Heading(PrCheckKind kind) => kind switch
    {
        PrCheckKind.OutdatedMigration => "Outdated migration",
        PrCheckKind.SnapshotChangedOnBothSides => "Model snapshot changed on both sides",
        PrCheckKind.MigrationOrder => "Migration order",
        PrCheckKind.LockRisk => "Lock risk",
        PrCheckKind.PendingModelChanges => "Model changes without a migration",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string PendingModelTitle(string context) => $"The {context} model has changes that no migration covers";

    public static string PendingModelBody(string context) =>
        $"`dotnet ef migrations has-pending-model-changes` reports that the {context} model differs from the model snapshot. " +
        "Deploying this branch won't apply those changes to the database.";

    public const string PendingModelFix =
        "Run `dotnet ef migrations add <Name>` and commit the migration. If the snapshot or a migration was edited by hand " +
        "(for example while resolving a merge), regenerate them instead of patching them.";

    public static string RiskLabel(LockRules.LockRisk risk) => risk switch
    {
        LockRules.LockRisk.Blocks => "Blocks",
        LockRules.LockRisk.BreaksDeploy => "Breaks deploy",
        LockRules.LockRisk.Warning => "Warning",
        LockRules.LockRisk.Check => "Check",
        _ => throw new ArgumentOutOfRangeException(nameof(risk)),
    };

    public static string OutdatedTitle(string id, IReadOnlyList<string> newerOnBase, string baseRef) =>
        newerOnBase.Count == 1
            ? $"{id} was created without {newerOnBase[0]} from {baseRef}"
            : $"{id} was created without {newerOnBase.Count} newer migrations from {baseRef}";

    public static string OutdatedBody(string baseRef, IReadOnlyList<string> describedNewer) =>
        $"{baseRef} has {Join(describedNewer)}, which this branch doesn't have. " +
        "This migration and the model snapshot were generated from a model without it, so after merging the snapshot may not match " +
        "the combined model and the next `dotnet ef migrations add` can pick up changes that don't belong to it. " +
        "Environments that already applied it would also apply this migration after it, out of order.";

    public static string RegenerateFix(string baseRef, string migrationName, string migrationFile, IReadOnlyList<string> snapshotFiles)
    {
        var restore = snapshotFiles.Count == 0
            ? string.Empty
            : $", restore the snapshot from {baseRef} (`git checkout {baseRef} -- {string.Join(" ", snapshotFiles)}`)";
        return $"Rebase on {baseRef}, delete this migration's files (`{migrationFile}` and its `.Designer.cs`){restore}, " +
               $"then run `dotnet ef migrations add {migrationName}` again. " +
               "Don't use `dotnet ef migrations remove` for this: after the rebase it would remove the newest migration, which isn't this one.";
    }

    public static string SnapshotTitle(string file, string baseRef) =>
        $"{file[(file.LastIndexOf('/') + 1)..]} changed on this branch and on {baseRef}";

    public static string SnapshotBody(string baseRef) =>
        $"Both this branch and {baseRef} changed the model snapshot since they diverged. Git can merge it without a conflict " +
        "and still produce a snapshot that doesn't match the combined model, so the next migration anyone adds can contain wrong operations.";

    public static string SnapshotFix(string baseRef, string file) =>
        $"Rebase on {baseRef}, take {baseRef}'s snapshot (`git checkout {baseRef} -- {file}`), delete the migrations this branch added, " +
        "and add them again with `dotnet ef migrations add`. Then `dotnet ef migrations has-pending-model-changes` should report none.";

    public static string OrderTitle(string id, string latestOnBase) => $"{id} sorts before {latestOnBase}";

    public static string OrderBody(string id, string latestOnBase, string baseRef) =>
        $"{latestOnBase} is already on {baseRef}. Environments that have applied it will apply {id} after it, " +
        "out of order, on a schema it wasn't written for; a fresh database applies it before. The two can end up different.";

    public static string MergeCommitNote(string baseRef, string branchTip) =>
        $"HEAD is a test merge of this branch into {baseRef}, so RowLock checked the branch itself ({branchTip[..Math.Min(7, branchTip.Length)]}). Pass --head to choose the commit explicitly.";

    public static string PrSuffix(int? prNumber) => prNumber is null ? string.Empty : $" (#{prNumber})";

    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };
}
