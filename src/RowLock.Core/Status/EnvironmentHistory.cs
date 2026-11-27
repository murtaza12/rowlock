namespace RowLock.Core.Status;

public enum HistoryState
{
    /// <summary>The history table was read successfully.</summary>
    Read,

    /// <summary>The database is reachable but has no history table: no migrations applied.</summary>
    NoHistoryTable,

    /// <summary>The database could not be read (timeout, login failure, …).</summary>
    Unreachable,
}

/// <summary>What one environment reported about its applied migrations.</summary>
public sealed record EnvironmentHistory
{
    private EnvironmentHistory(string name, HistoryState state, IReadOnlySet<string> appliedIds, string? unreachableReason)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Environment name must not be empty.", nameof(name));
        }

        Name = name;
        State = state;
        AppliedIds = appliedIds;
        UnreachableReason = unreachableReason;
    }

    public string Name { get; }

    public HistoryState State { get; }

    /// <summary>Applied migration IDs. Empty unless <see cref="State"/> is <see cref="HistoryState.Read"/>.</summary>
    public IReadOnlySet<string> AppliedIds { get; }

    /// <summary>Masked, user-safe reason. Never contains a connection string.</summary>
    public string? UnreachableReason { get; }

    public static EnvironmentHistory Applied(string name, IEnumerable<string> appliedIds) =>
        new(name, HistoryState.Read, new HashSet<string>(appliedIds, StringComparer.Ordinal), null);

    public static EnvironmentHistory NoHistoryTable(string name) =>
        new(name, HistoryState.NoHistoryTable, new HashSet<string>(StringComparer.Ordinal), null);

    public static EnvironmentHistory Unreachable(string name, string maskedReason) =>
        new(name, HistoryState.Unreachable, new HashSet<string>(StringComparer.Ordinal), maskedReason);
}
