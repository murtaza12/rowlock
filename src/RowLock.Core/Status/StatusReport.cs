namespace RowLock.Core.Status;

/// <summary>State of one migration in one environment (one table cell).</summary>
public enum MigrationState
{
    /// <summary>In code and applied.</summary>
    Applied,

    /// <summary>In code, not applied, newer than the latest applied migration ("behind").</summary>
    Pending,

    /// <summary>In code, not applied, older than the latest applied migration.</summary>
    Gap,

    /// <summary>Applied but not in code.</summary>
    NotInCode,

    /// <summary>Neither in code nor applied here (it only exists in another environment).</summary>
    Absent,

    /// <summary>The environment could not be read.</summary>
    Unknown,
}

public enum FindingKind
{
    NotInCode,
    Gap,
    Behind,
    InSync,
    Unreachable,
}

public sealed record Finding(
    FindingKind Kind,
    string Environment,
    string Title,
    string Body,
    IReadOnlyList<string> MigrationIds);

/// <summary>Comparison result for one environment.</summary>
public sealed record EnvironmentComparison(
    string Name,
    HistoryState State,
    string? UnreachableReason,
    string? Latest,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Gaps,
    IReadOnlyList<string> Pending,
    IReadOnlyList<string> NotInCode)
{
    /// <summary>
    /// Applied migrations that belong to another DbContext in the code (shared history table).
    /// Not part of the comparison and never a finding. Sorted ordinally by ID.
    /// </summary>
    public IReadOnlyList<OtherContextMigration> OtherContexts { get; init; } = [];

    public bool IsReachable => State != HistoryState.Unreachable;

    public bool InSync => IsReachable && Gaps.Count == 0 && Pending.Count == 0 && NotInCode.Count == 0;
}

/// <summary>An applied migration that belongs to another DbContext in the code.</summary>
public sealed record OtherContextMigration(string Id, string Context);

/// <summary>One table row: a migration ID and its state in code and in each environment.</summary>
public sealed record MigrationRow(
    string Id,
    bool InCode,
    IReadOnlyDictionary<string, MigrationState> States);

public sealed record StatusReport(
    IReadOnlyList<string> CodeMigrations,
    IReadOnlyList<EnvironmentComparison> Environments,
    IReadOnlyList<MigrationRow> Rows,
    IReadOnlyList<Finding> Findings,
    string Summary)
{
    public int OutOfSyncCount => Environments.Count(e => e.IsReachable && !e.InSync);

    public bool AllUnreachable => Environments.Count > 0 && Environments.All(e => !e.IsReachable);

    /// <summary>Distinct other-context migrations across all environments, sorted by ID.</summary>
    public IReadOnlyList<OtherContextMigration> IgnoredOtherContexts =>
        Environments.SelectMany(e => e.OtherContexts)
            .DistinctBy(m => m.Id, StringComparer.Ordinal)
            .OrderBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
}
