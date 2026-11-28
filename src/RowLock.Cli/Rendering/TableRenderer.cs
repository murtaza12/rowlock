using RowLock.Cli.Status;
using RowLock.Core.Status;
using Spectre.Console;

namespace RowLock.Cli.Rendering;

public static class TableRenderer
{
    public static void Render(StatusView view, IAnsiConsole console)
    {
        var report = view.Report;
        var envs = report.Environments;

        console.MarkupLine($"[bold]{Markup.Escape(view.ContextName)}[/]: {report.CodeMigrations.Count} migration(s) in code");
        console.WriteLine();

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn(new TableColumn("Migration").NoWrap()); // IDs must stay copy-pasteable.
        table.AddColumn(new TableColumn("Code").NoWrap());
        foreach (var e in envs)
        {
            table.AddColumn(Markup.Escape(e.Name));
        }

        foreach (var row in report.Rows)
        {
            var cells = new List<string>
            {
                Markup.Escape(row.Id),
                row.InCode ? $"[green]{FindingText.CodeLabel(true)}[/]" : $"[red]{FindingText.CodeLabel(false)}[/]",
            };
            cells.AddRange(envs.Select(e => Cell(row.States[e.Name])));
            table.AddRow(cells.ToArray());
        }

        console.Write(table);
        if (FindingText.IgnoredOtherContexts(report.IgnoredOtherContexts) is { } ignored)
        {
            console.MarkupLine($"[grey]{Markup.Escape(ignored)}[/]");
        }

        console.WriteLine();

        foreach (var e in envs.Where(e => e.State == HistoryState.NoHistoryTable))
        {
            console.MarkupLine($"[grey]{Markup.Escape(e.Name)} has no migration history table, so no migrations are applied there.[/]");
        }

        var outOfSync = report.OutOfSyncCount > 0;
        console.MarkupLine(outOfSync ? $"[bold yellow]{Markup.Escape(report.Summary)}[/]" : $"[bold green]{Markup.Escape(report.Summary)}[/]");
        console.WriteLine();

        foreach (var f in report.Findings)
        {
            console.MarkupLine($"[{KindColour(f.Kind)}]●[/] [bold]{FindingText.KindLabel(f.Kind)}:[/] {Markup.Escape(f.Title)}");
            if (!string.IsNullOrEmpty(f.Body))
            {
                console.MarkupLine($"  [grey]{Markup.Escape(f.Body)}[/]");
            }
        }

        if (view.Warnings.Count > 0)
        {
            console.WriteLine();
            foreach (var w in view.Warnings)
            {
                console.MarkupLine($"[yellow]warning:[/] {Markup.Escape(w.FilePath)}: {Markup.Escape(w.Message)}");
            }
        }
    }

    private static string Cell(MigrationState state)
    {
        var text = Markup.Escape(FindingText.StateLabel(state));
        return state switch
        {
            MigrationState.Applied => $"[green]{text}[/]",
            MigrationState.Pending => $"[gold1]{text}[/]",
            MigrationState.Gap => $"[darkorange]{text}[/]",
            MigrationState.NotInCode => $"[red]{text}[/]",
            _ => $"[grey]{text}[/]",
        };
    }

    private static string KindColour(FindingKind kind) => kind switch
    {
        FindingKind.NotInCode => "red",
        FindingKind.Gap => "darkorange",
        FindingKind.Behind => "gold1",
        FindingKind.InSync => "green",
        _ => "grey",
    };
}
