using System.Text.Json;
using RowLock.Cli.Config;
using RowLock.Cli.Status;
using RowLock.Core.Status;

namespace RowLock.Cli.Rendering;

/// <summary>
/// Stable, documented JSON (schemaVersion 1). Adding fields is allowed within a version;
/// renaming or removing one bumps schemaVersion. Environments are keyed by their config name.
/// </summary>
public static class JsonRenderer
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string Render(StatusView view)
    {
        var report = view.Report;
        var nameByLabel = view.Environments.ToDictionary(e => e.Label, e => e.Name, StringComparer.Ordinal);

        var dto = new
        {
            schemaVersion = SchemaVersion,
            context = view.ContextName,
            summary = report.Summary,
            outOfSyncCount = report.OutOfSyncCount,
            environmentCount = report.Environments.Count,
            code = report.CodeMigrations,
            environments = report.Environments.Select((c, i) => new
            {
                name = view.Environments[i].Name,
                label = c.Name,
                provider = OptionParsers.ProviderName(view.Environments[i].Provider),
                state = c.State switch
                {
                    HistoryState.Read => "read",
                    HistoryState.NoHistoryTable => "no-history-table",
                    _ => "unreachable",
                },
                reason = c.UnreachableReason,
                inSync = c.InSync,
                latest = c.Latest,
                applied = c.Applied,
                gaps = c.Gaps,
                pending = c.Pending,
                notInCode = c.NotInCode,
                otherContexts = c.OtherContexts.Select(o => new { id = o.Id, context = o.Context }),
            }),
            migrations = report.Rows.Select(r => new
            {
                id = r.Id,
                inCode = r.InCode,
                environments = view.Environments.ToDictionary(e => e.Name, e => StateKey(r.States[e.Label])),
            }),
            findings = report.Findings.Select(f => new
            {
                kind = KindKey(f.Kind),
                environment = nameByLabel[f.Environment],
                title = f.Title,
                body = f.Body,
                migrationIds = f.MigrationIds,
            }),
            warnings = view.Warnings.Select(w => new { file = w.FilePath, message = w.Message }),
        };

        // Same bytes on every OS.
        return JsonSerializer.Serialize(dto, Options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    public static string StateKey(MigrationState state) => state switch
    {
        MigrationState.Applied => "applied",
        MigrationState.Pending => "pending",
        MigrationState.Gap => "gap",
        MigrationState.NotInCode => "not-in-code",
        MigrationState.Absent => "absent",
        MigrationState.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    public static string KindKey(FindingKind kind) => kind switch
    {
        FindingKind.NotInCode => "not-in-code",
        FindingKind.Gap => "gap",
        FindingKind.Behind => "behind",
        FindingKind.InSync => "in-sync",
        FindingKind.Unreachable => "unreachable",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
