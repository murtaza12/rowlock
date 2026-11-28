using System.Text;
using RowLock.Cli.Status;
using RowLock.Core.Status;

namespace RowLock.Cli.Rendering;

/// <summary>
/// Markdown for PRs, wikis and chat. Intended to match the website's "Copy as markdown";
/// if the website's format changes, change it here and in the golden test together.
/// </summary>
public static class MarkdownRenderer
{
    public static string Render(StatusView view)
    {
        var report = view.Report;
        var envs = report.Environments.Select(e => e.Name).ToList();
        var sb = new StringBuilder();

        void Line(string text = "") => sb.Append(text).Append('\n');

        Line($"**{Escape(report.Summary)}**");
        Line();
        Line("| Migration | Code | " + string.Join(" | ", envs.Select(Escape)) + " |");
        Line("|---|---|" + string.Concat(envs.Select(_ => "---|")));
        foreach (var row in report.Rows)
        {
            var cells = envs.Select(e => FindingText.StateLabel(row.States[e]));
            Line($"| `{row.Id}` | {FindingText.CodeLabel(row.InCode)} | " + string.Join(" | ", cells) + " |");
        }

        if (FindingText.IgnoredOtherContexts(report.IgnoredOtherContexts) is { } ignored)
        {
            Line();
            Line($"_{Escape(ignored)}_");
        }

        Line();
        foreach (var f in report.Findings)
        {
            var body = string.IsNullOrEmpty(f.Body) ? string.Empty : " " + Escape(f.Body);
            Line($"- **{FindingText.KindLabel(f.Kind)}:** {Escape(f.Title)}.{body}");
        }

        return sb.ToString();
    }

    private static string Escape(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);
}
