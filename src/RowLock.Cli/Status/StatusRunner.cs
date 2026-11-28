using RowLock.Cli.Config;
using RowLock.Cli.Rendering;
using RowLock.Core.History;
using RowLock.Core.Migrations;
using RowLock.Core.Status;

namespace RowLock.Cli.Status;

public static class ExitCodes
{
    public const int Ok = 0;
    public const int DriftMatchedFailOn = 1;
    public const int UsageError = 2;
    public const int AllUnreachable = 3;

    public static int For(StatusReport report, FailOn failOn)
    {
        if (report.AllUnreachable)
        {
            return AllUnreachable;
        }

        bool Has(FindingKind kind) => report.Findings.Any(f => f.Kind == kind);

        var matched =
            (failOn.HasFlag(FailOn.NotInCode) && Has(FindingKind.NotInCode)) ||
            (failOn.HasFlag(FailOn.Gap) && Has(FindingKind.Gap)) ||
            (failOn.HasFlag(FailOn.Behind) && Has(FindingKind.Behind)) ||
            (failOn.HasFlag(FailOn.Unreachable) && Has(FindingKind.Unreachable));

        return matched ? DriftMatchedFailOn : Ok;
    }
}

/// <summary>Everything a renderer needs.</summary>
/// <param name="Environments">Same order as <c>Report.Environments</c>.</param>
public sealed record StatusView(
    StatusReport Report,
    string ContextName,
    IReadOnlyList<ResolvedEnvironment> Environments,
    IReadOnlyList<DiscoveryWarning> Warnings);

public sealed class StatusRunner(
    Func<StatusOptions, IMigrationSource> migrationSource,
    EnvironmentsReader environmentsReader,
    Func<string, string?> getEnvironmentVariable)
{
    /// <exception cref="Core.RowLockUsageException">Project, folder or context problems (exit code 2).</exception>
    public async Task<StatusView> BuildAsync(StatusOptions options, CancellationToken cancellationToken)
    {
        var discovery = migrationSource(options).Discover();
        var selection = ContextSelector.Select(discovery, options.Context);

        // Contexts sharing one history table: their rows are not "not in code" for the selected context.
        var otherContexts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in discovery.Migrations
                     .Where(m => m.ContextName != selection.ContextName)
                     .OrderBy(m => m.ContextName, StringComparer.Ordinal))
        {
            otherContexts.TryAdd(m.Id, m.ContextName);
        }

        // Environments whose variable isn't set are reported as unreachable; the rest are read in parallel.
        var histories = new EnvironmentHistory?[options.Environments.Count];
        var toRead = new List<(int Index, EnvironmentTarget Target)>();
        for (var i = 0; i < options.Environments.Count; i++)
        {
            var env = options.Environments[i];
            var connectionString = getEnvironmentVariable(env.ConnectionStringEnv);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                histories[i] = EnvironmentHistory.Unreachable(env.Label,
                    $"Environment variable {env.ConnectionStringEnv} is not set. Set it to this environment's connection string.");
            }
            else
            {
                toRead.Add((i, new EnvironmentTarget(env.Label, env.Provider, connectionString, env.HistorySchema, env.HistoryTable)));
            }
        }

        var read = await environmentsReader.ReadAllAsync(toRead.Select(t => t.Target).ToList(), cancellationToken).ConfigureAwait(false);
        for (var j = 0; j < toRead.Count; j++)
        {
            histories[toRead[j].Index] = read[j];
        }

        var report = MigrationComparer.Compare(selection.Migrations.Select(m => m.Id), histories.Select(h => h!).ToList(), otherContexts);
        return new StatusView(report, selection.ContextName, options.Environments, selection.Warnings);
    }

    public static void Render(StatusView view, OutputFormat format, TextWriter stdout, TextWriter stderr, Spectre.Console.IAnsiConsole console)
    {
        switch (format)
        {
            case OutputFormat.Json:
                WarningsTo(stderr, view);
                stdout.Write(JsonRenderer.Render(view));
                break;
            case OutputFormat.Markdown:
                WarningsTo(stderr, view);
                stdout.Write(MarkdownRenderer.Render(view));
                break;
            default:
                TableRenderer.Render(view, console);
                break;
        }
    }

    // Keep stdout machine-readable for json/markdown: warnings go to stderr.
    private static void WarningsTo(TextWriter stderr, StatusView view)
    {
        foreach (var w in view.Warnings)
        {
            stderr.WriteLine($"warning: {w.FilePath}: {w.Message}");
        }
    }
}
