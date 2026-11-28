using RowLock.Core.History;

namespace RowLock.Cli.Config;

public enum OutputFormat
{
    Table,
    Json,
    Markdown,
}

[Flags]
public enum FailOn
{
    None = 0,
    NotInCode = 1,
    Gap = 2,
    Behind = 4,
    Unreachable = 8,
}

/// <summary>An environment to read. Holds the NAME of the variable with the connection string, never the value.</summary>
public sealed record ResolvedEnvironment(
    string Name,
    string Label,
    DatabaseProvider Provider,
    string ConnectionStringEnv,
    string? HistorySchema,
    string? HistoryTable);

/// <summary>Everything `rowlock status` needs, after merging rowlock.json with CLI flags.</summary>
public sealed record StatusOptions(
    string ProjectPath,
    string MigrationsFolder,
    string? Context,
    IReadOnlyList<ResolvedEnvironment> Environments,
    OutputFormat Format,
    FailOn FailOn);
