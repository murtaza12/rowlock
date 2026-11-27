namespace RowLock.Core.Migrations;

public sealed record ContextSelection(
    string ContextName,
    IReadOnlyList<CodeMigration> Migrations,
    IReadOnlyList<DiscoveryWarning> Warnings);

/// <summary>Picks the DbContext whose migrations RowLock compares.</summary>
public static class ContextSelector
{
    /// <param name="requestedContext">Value of <c>--context</c> / <c>"context"</c>; simple or namespace-qualified name. Null if not given.</param>
    /// <exception cref="RowLockUsageException">No migrations, unknown context, or several contexts and none chosen.</exception>
    public static ContextSelection Select(MigrationDiscovery discovery, string? requestedContext)
    {
        var all = discovery.Migrations;
        if (all.Count == 0)
        {
            throw new RowLockUsageException(
                $"No EF Core migrations found in {discovery.SearchedLocation}. " +
                "Check --project points at the project that contains your migrations, and set --migrations-folder if they are not in 'Migrations'.");
        }

        var contexts = all
            .GroupBy(m => m.ContextName, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        var contextList = string.Join(", ", contexts.Select(g => g.Key));

        IGrouping<string, CodeMigration> chosen;
        if (string.IsNullOrWhiteSpace(requestedContext))
        {
            if (contexts.Count > 1)
            {
                throw new RowLockUsageException(
                    $"Found migrations for {contexts.Count} DbContexts: {contextList}. " +
                    $"Choose one with --context (for example --context {contexts[0].Key}) or set \"context\" in rowlock.json.");
            }

            chosen = contexts[0];
        }
        else
        {
            var requested = requestedContext.Trim().Replace("global::", string.Empty, StringComparison.Ordinal);
            var match = contexts.FirstOrDefault(g =>
                g.Key == requested || g.Any(m => m.ContextTypeAsWritten == requested));

            if (match is null)
            {
                var nearMiss = contexts.FirstOrDefault(g => string.Equals(g.Key, requested, StringComparison.OrdinalIgnoreCase));
                var hint = nearMiss is null ? string.Empty : $" Did you mean {nearMiss.Key}? Context names are case-sensitive.";
                throw new RowLockUsageException(
                    $"No migrations found for DbContext '{requested}'. Contexts with migrations: {contextList}.{hint}");
            }

            chosen = match;
        }

        var migrations = chosen.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
        var warnings = discovery.Warnings.ToList();
        warnings.AddRange(migrations
            .GroupBy(m => m.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => new DiscoveryWarning(
                string.Join(", ", g.Select(m => m.FilePath)),
                $"Migration ID {g.Key} is defined more than once for {chosen.Key}. EF Core will fail on this; delete the duplicate.")));

        return new ContextSelection(chosen.Key, migrations, warnings);
    }
}
