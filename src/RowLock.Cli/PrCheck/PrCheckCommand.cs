using System.ComponentModel;
using RowLock.Cli.Config;
using RowLock.Cli.Status;
using RowLock.Core;
using RowLock.Core.PrCheck;
using RowLock.Data.Git;
using Spectre.Console.Cli;

namespace RowLock.Cli.PrCheck;

public sealed class PrCheckSettings : CommandSettings
{
    [CommandOption("-b|--base <REF>")]
    [Description("Branch the pull request merges into, e.g. origin/main. Required.")]
    public string? Base { get; set; }

    [CommandOption("-p|--project <PATH>")]
    [Description("Folder or .csproj that contains the migrations. Default: \"project\" in rowlock.json, else the current folder.")]
    public string? Project { get; set; }

    [CommandOption("-c|--context <NAME>")]
    [Description("DbContext to check. Required when the project has migrations for more than one.")]
    public string? Context { get; set; }

    [CommandOption("--migrations-folder <PATH>")]
    [Description("Migrations folder, relative to the project. Default: Migrations.")]
    public string? MigrationsFolder { get; set; }

    [CommandOption("-f|--format <FORMAT>")]
    [Description("text (default), markdown (for a PR comment) or json.")]
    public string? Format { get; set; }

    [CommandOption("--fail-on <CHECKS>")]
    [Description("Exit 1 when any of these are found: outdated, snapshot, order, any. Comma-separated. Default: never fail.")]
    public string? FailOn { get; set; }

    [CommandOption("--skip-when-clean")]
    [Description("Print nothing when there are no findings (so no PR comment is posted).")]
    public bool SkipWhenClean { get; set; }

    [CommandOption("--config <PATH>")]
    [Description("Path to rowlock.json. Default: search the current folder and its parents up to the git root.")]
    public string? Config { get; set; }
}

[Description("Check a pull request's migrations against the branch it merges into.")]
public sealed class PrCheckCommand : Command<PrCheckSettings>
{
    public override int Execute(CommandContext context, PrCheckSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Base))
        {
            throw new RowLockUsageException("--base is required, for example: rowlock pr-check --base origin/main");
        }

        var format = settings.Format?.Trim().ToLowerInvariant() switch
        {
            null or "" or "text" => "text",
            "markdown" or "md" => "markdown",
            "json" => "json",
            _ => throw new RowLockUsageException($"Unknown --format '{settings.Format}'. Use text, markdown or json."),
        };
        var failOn = ParseFailOn(settings.FailOn);

        var cwd = Directory.GetCurrentDirectory();
        var configPath = settings.Config ?? ConfigFile.Find(cwd);
        var config = configPath is null ? null : ConfigFile.Load(configPath);

        var project = settings.Project is not null
            ? Path.GetFullPath(settings.Project, cwd)
            : Path.GetFullPath(config?.Project ?? ".", config?.Directory ?? cwd);
        if (project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            project = Path.GetDirectoryName(project)!;
        }

        var git = GitProcessClient.Open(cwd);
        var relativeProject = Path.GetRelativePath(git.RepositoryRoot, project).Replace('\\', '/');
        if (relativeProject.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativeProject))
        {
            throw new RowLockUsageException($"The project folder is outside the git repository at {git.RepositoryRoot}. Check --project.");
        }

        var migrationsFolder = (settings.MigrationsFolder ?? config?.MigrationsFolder ?? "Migrations").Replace('\\', '/').Trim('/');
        var migrationsDirectory = relativeProject == "." ? migrationsFolder : $"{relativeProject}/{migrationsFolder}";

        var report = PrChecker.Run(git, new PrCheckRequest(settings.Base.Trim(), migrationsDirectory, settings.Context ?? config?.Context));

        foreach (var w in report.Warnings)
        {
            Console.Error.WriteLine($"warning: {w.FilePath}: {w.Message}");
        }

        if (!(settings.SkipWhenClean && report.Findings.Count == 0))
        {
            Console.Out.Write(format switch
            {
                "markdown" => PrCheckRenderers.Markdown(report),
                "json" => PrCheckRenderers.Json(report),
                _ => PrCheckRenderers.Text(report),
            });
        }

        return report.Findings.Any(f => failOn.Contains(f.Kind)) ? ExitCodes.DriftMatchedFailOn : ExitCodes.Ok;
    }

    public static HashSet<PrCheckKind> ParseFailOn(string? value)
    {
        var result = new HashSet<PrCheckKind>();
        foreach (var part in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "outdated": result.Add(PrCheckKind.OutdatedMigration); break;
                case "snapshot": result.Add(PrCheckKind.SnapshotChangedOnBothSides); break;
                case "order": result.Add(PrCheckKind.MigrationOrder); break;
                case "any": result.UnionWith(Enum.GetValues<PrCheckKind>()); break;
                default:
                    throw new RowLockUsageException($"Unknown --fail-on value '{part}'. Use a comma-separated list of: outdated, snapshot, order, any.");
            }
        }

        return result;
    }
}
