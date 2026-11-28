namespace RowLock.Core.Status;

/// <summary>
/// Every user-facing sentence of the status comparison, in one place.
/// Must stay word-for-word identical to the website's Environment Compare.
/// </summary>
public static class FindingText
{
    public static string NotInCodeTitle(string env, string id) => $"{env} has {id}";

    public static string NotInCodeBody(string env, string id) =>
        $"{id} is applied to {env} but is not in your code. It came from another branch, a local experiment or a manual hotfix. " +
        "Commit it or remove it before the next deploy.";

    public static string GapTitle(string env, string id) => $"{env} is missing {id}";

    public static string GapBody(string env, string id) =>
        $"{env} has newer migrations applied but not {id}. " +
        "The next update will apply it on top of a schema it wasn't written for.";

    public static string BehindTitle(string env, int count) =>
        $"{env} is {count} {(count == 1 ? "migration" : "migrations")} behind";

    public static string BehindBody(IReadOnlyList<string> pendingIds) =>
        $"Not applied yet: {string.Join(", ", pendingIds)}.";

    public static string InSyncTitle(string env) => $"{env} matches your code";

    public static string UnreachableTitle(string env) => $"{env} is unreachable";

    public static string UnreachableBody(string maskedReason) => maskedReason;

    public static string KindLabel(FindingKind kind) => kind switch
    {
        FindingKind.NotInCode => "Not in code",
        FindingKind.Gap => "Gap",
        FindingKind.Behind => "Behind",
        FindingKind.InSync => "In sync",
        FindingKind.Unreachable => "Unreachable",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Table cell text for an environment column. Empty for <see cref="MigrationState.Absent"/>.</summary>
    public static string StateLabel(MigrationState state) => state switch
    {
        MigrationState.Applied => "applied",
        MigrationState.Pending => "pending",
        MigrationState.Gap => "gap",
        MigrationState.NotInCode => "not in code",
        MigrationState.Absent => string.Empty,
        MigrationState.Unknown => "?",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    /// <summary>Table cell text for the Code column.</summary>
    public static string CodeLabel(bool inCode) => inCode ? "yes" : "missing";

    public static string Summary(int outOfSync, int compared) =>
        compared == 0
            ? "No environments could be read"
            : outOfSync == 0
            ? $"All {compared} environments match your code"
            : $"{outOfSync} of {compared} environments are out of sync with your code";

    /// <summary>
    /// Quiet note under the table, e.g. "Ignored 3 migrations that belong to ReportingDbContext."
    /// Null when nothing was ignored. Never a finding.
    /// </summary>
    public static string? IgnoredOtherContexts(IReadOnlyList<OtherContextMigration> ignored)
    {
        if (ignored.Count == 0)
        {
            return null;
        }

        var contexts = ignored.Select(m => m.Context).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var names = contexts.Count == 1
            ? contexts[0]
            : string.Join(", ", contexts.Take(contexts.Count - 1)) + " and " + contexts[^1];
        return ignored.Count == 1
            ? $"Ignored 1 migration that belongs to {names}."
            : $"Ignored {ignored.Count} migrations that belong to {names}.";
    }
}
