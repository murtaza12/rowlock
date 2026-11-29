using System.Text;
using System.Text.Json;
using RowLock.Core.PrCheck;

namespace RowLock.Cli.PrCheck;

public static class PrCheckRenderers
{
    /// <summary>Hidden marker the GitHub Action uses to find and edit its own comment.</summary>
    public const string Marker = "<!-- rowlock -->";

    public static string Markdown(PrCheckReport report)
    {
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append('\n');

        Line(Marker);
        if (report.Findings.Count == 0)
        {
            // action/run.sh detects a clean report by this line starting "**No migration conflicts found.**".
            Line($"**{report.Summary}.** {PrCheckText.CleanDetail(report.AddedMigrations.Count, Code(report.BaseRef))}");
        }
        else
        {
            Line($"**{report.Summary.Replace(report.BaseRef, Code(report.BaseRef), StringComparison.Ordinal)}.**");
            foreach (var group in report.Findings.GroupBy(f => f.Kind))
            {
                Line();
                Line($"#### {PrCheckText.Heading(group.Key)}");
                Line();
                foreach (var f in group)
                {
                    Line($"- **{f.Title}** (`{Location(f)}`)<br>{f.Body}<br>**Fix:** {f.Fix}");
                }
            }
        }

        foreach (var note in report.Notes)
        {
            Line();
            Line($"> {note}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Plain text for a terminal. With a <paramref name="width"/>, lines are word-wrapped to it (never inside a word)
    /// and continuation lines hang under the text after the bullet. Without one, nothing is wrapped.
    /// </summary>
    public static string Text(PrCheckReport report, int? width = null)
    {
        var sb = new StringBuilder();
        void Line(string text = "", int hang = 0) => AppendWrapped(sb, text, hang, width);

        if (report.Findings.Count == 0)
        {
            Line($"{report.Summary}. {PrCheckText.CleanDetail(report.AddedMigrations.Count, report.BaseRef)}");
        }
        else
        {
            Line(report.Summary);
            foreach (var group in report.Findings.GroupBy(f => f.Kind))
            {
                Line();
                Line(PrCheckText.Heading(group.Key));
                foreach (var f in group)
                {
                    Line($"  - {f.Title}", 4);
                    Line($"    {Location(f)}", 4);
                    Line($"    {Plain(f.Body)}", 4);
                    Line($"    Fix: {Plain(f.Fix)}", 4);
                }
            }
        }

        foreach (var note in report.Notes)
        {
            Line();
            Line($"Note: {note}", 6);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Appends <paramref name="line"/> (which may start with an indent or bullet) wrapped at <paramref name="width"/>.
    /// Continuation lines start with <paramref name="hang"/> spaces. A word longer than the room left gets a line of
    /// its own and runs past the width rather than being split.
    /// </summary>
    internal static void AppendWrapped(StringBuilder sb, string line, int hang, int? width)
    {
        var prefixLength = line.Length - line.TrimStart(' ').Length;
        if (width is not { } max || line.Length <= max)
        {
            sb.Append(line).Append('\n');
            return;
        }

        var current = new StringBuilder(line, 0, prefixLength, line.Length);
        var lineHasWord = false;
        foreach (var word in line[prefixLength..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (lineHasWord && current.Length + 1 + word.Length > max)
            {
                sb.Append(current).Append('\n');
                current.Clear().Append(' ', hang);
                lineHasWord = false;
            }

            current.Append(lineHasWord ? " " : string.Empty).Append(word);
            lineHasWord = true;
        }

        sb.Append(current).Append('\n');
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>schemaVersion 1. Adding fields is allowed; renaming or removing bumps the version.</summary>
    public static string Json(PrCheckReport report)
    {
        var dto = new
        {
            schemaVersion = 1,
            @base = report.BaseRef,
            baseCommit = report.BaseCommit,
            head = report.HeadCommit,
            mergeBase = report.MergeBase,
            context = report.ContextName,
            summary = report.Summary,
            addedMigrations = report.AddedMigrations.Select(m => new { id = m.Id, file = m.FilePath }),
            findings = report.Findings.Select(f => new
            {
                check = KindKey(f.Kind),
                migrationId = f.MigrationId,
                file = f.File,
                title = f.Title,
                body = Plain(f.Body),
                fix = Plain(f.Fix),
                relatedMigrationIds = f.RelatedMigrationIds,
                risk = f.Risk is null ? null : RiskKey(f.Risk.Value),
                line = f.Line,
            }),
            warnings = report.Warnings.Select(w => new { file = w.FilePath, message = w.Message }),
            notes = report.Notes,
        };

        return JsonSerializer.Serialize(dto, JsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    public static string KindKey(PrCheckKind kind) => kind switch
    {
        PrCheckKind.OutdatedMigration => "outdated",
        PrCheckKind.SnapshotChangedOnBothSides => "snapshot",
        PrCheckKind.MigrationOrder => "order",
        PrCheckKind.LockRisk => "lock",
        PrCheckKind.PendingModelChanges => "model",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string RiskKey(Core.LockRules.LockRisk risk) => risk switch
    {
        Core.LockRules.LockRisk.Blocks => "blocks",
        Core.LockRules.LockRisk.BreaksDeploy => "breaks",
        Core.LockRules.LockRisk.Warning => "warning",
        Core.LockRules.LockRisk.Check => "check",
        _ => throw new ArgumentOutOfRangeException(nameof(risk)),
    };

    /// <summary>The --fail-on key that matches this finding.</summary>
    public static string FailOnKey(PrFinding f) => f.Risk is { } r ? "lock-" + RiskKey(r) : KindKey(f.Kind);

    private static string Location(PrFinding f) => f.Line is { } line ? $"{f.File}:{line}" : f.File;

    private static string Code(string text) => $"`{text}`";

    private static string Plain(string text) => text.Replace("`", string.Empty, StringComparison.Ordinal);
}
