namespace RowLock.Core.History;

public enum DatabaseProvider
{
    SqlServer,
    Postgres,
}

/// <summary>One environment to read. Holds a secret: never log it, and <see cref="ToString"/> never prints it.</summary>
public sealed class EnvironmentTarget
{
    public const string DefaultHistoryTable = "__EFMigrationsHistory";

    public EnvironmentTarget(string name, DatabaseProvider provider, string connectionString, string? historySchema = null, string? historyTable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        Name = name;
        Provider = provider;
        ConnectionString = connectionString;
        HistorySchema = string.IsNullOrWhiteSpace(historySchema) ? DefaultSchema(provider) : historySchema;
        HistoryTable = string.IsNullOrWhiteSpace(historyTable) ? DefaultHistoryTable : historyTable;
    }

    public string Name { get; }

    public DatabaseProvider Provider { get; }

    public string ConnectionString { get; }

    public string HistorySchema { get; }

    public string HistoryTable { get; }

    public static string DefaultSchema(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.SqlServer => "dbo",
        DatabaseProvider.Postgres => "public",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null),
    };

    public override string ToString() => $"{Name} ({Provider})";
}

/// <summary>Reads applied migration IDs from one environment's history table.</summary>
public interface IHistoryReader
{
    DatabaseProvider Provider { get; }

    /// <summary>
    /// Returns <see cref="Status.HistoryState.Read"/>, <see cref="Status.HistoryState.NoHistoryTable"/> or
    /// <see cref="Status.HistoryState.Unreachable"/>. Must not throw for database errors; throws
    /// <see cref="OperationCanceledException"/> when the token fires (the caller turns that into a timeout).
    /// The reason text must never contain the connection string.
    /// </summary>
    Task<Status.EnvironmentHistory> ReadAsync(EnvironmentTarget target, CancellationToken cancellationToken);
}
