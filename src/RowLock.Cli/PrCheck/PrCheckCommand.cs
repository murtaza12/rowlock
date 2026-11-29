using System.ComponentModel;
using RowLock.Cli.Config;
using RowLock.Cli.Status;
using RowLock.Core;
using RowLock.Core.History;
using RowLock.Core.PrCheck;
using RowLock.Data.Ef;
using RowLock.Data.Git;
using Spectre.Console.Cli;

namespace RowLock.Cli.PrCheck;

public sealed class PrCheckSettings : CommandSettings
{
    [CommandOption("-b|--base <REF>")]
    [Description("Branch the pull request merges into, e.g. origin/main. Required.")]
    public string? Base { get; set; }

    [CommandOption("--head <REF>")]
    [Description("The pull request's branch tip. Default: HEAD; if HEAD is a CI test merge into --base, its branch parent.")]
    public string? Head { get; set; }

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
    [Description("Exit 1 when any of these are found: outdated, snapshot, order, lock-blocks, lock-breaks, lock-warning, lock-check, any (all but lock-check). Comma-separated. Default: never fail.")]
    public string? FailOn { get; set; }

    [CommandOption("--lock-rules")]
    [Description("Also check the Up() of added migrations for operations that lock tables or break a rolling deploy.")]
    public bool LockRules { get; set; }

    [CommandOption("--check-model")]
    [Description("Also run dotnet ef migrations has-pending-model-changes (EF Core 8+) to catch model changes with no migration. Builds the project; skipped with a note if dotnet-ef isn't available.")]
    public bool CheckModel { get; set; }

    [CommandOption("--startup-project <PATH>")]
    [Description("Startup project for --check-model, when it isn't the migrations project. Default: the --project.")]
    public string? StartupProject { get; set; }

    [CommandOption("--provider <PROVIDER>")]
    [Description("Database for --lock-rules: sqlserver or postgres. Default: the provider in rowlock.json, if all environments share one.")]
    public string? Provider { get; set; }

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

        DatabaseProvider? lockProvider = null;
        if (settings.LockRules)
        {
            lockProvider = settings.Provider is not null
                ? OptionParsers.ParseProvider(settings.Provider, "--provider")
                : ProviderFromConfig(config)
                  ?? throw new RowLockUsageException(
                      "--lock-rules needs to know the database: pass --provider sqlserver or --provider postgres (or list environments with one provider in rowlock.json).");
        }
        else if (settings.Provider is not null)
        {
            throw new RowLockUsageException("--provider only matters with --lock-rules. Add --lock-rules, or remove --provider.");
        }

        var report = PrChecker.Run(git, new PrCheckRequest(
            settings.Base.Trim(), migrationsDirectory, settings.Context ?? config?.Context, lockProvider,
            string.IsNullOrWhiteSpace(settings.Head) ? null : settings.Head.Trim()));

        if (settings.CheckModel)
        {
            // Runs against the working tree (in CI, the checked-out HEAD). Pass the context we resolved, so
            // dotnet ef doesn't have to guess when the project has several.
            var startup = settings.StartupProject is null ? project : Path.GetFullPath(settings.StartupProject, cwd);
            var result = DotnetEfModelChecker.Check(cwd, project, startup, report.ContextName);
            report = report.WithModelCheck(result, relativeProject);
        }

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
                _ => PrCheckRenderers.Text(report, TerminalWidth()),
            });
        }

        return report.Findings.Any(f => failOn.Contains(PrCheckRenderers.FailOnKey(f))) ? ExitCodes.DriftMatchedFailOn : ExitCodes.Ok;
    }

    /// <summary>The console's width when writing to a terminal; null (no wrapping) when output is redirected.</summary>
    private static int? TerminalWidth()
    {
        if (Console.IsOutputRedirected)
        {
            return null;
        }

        try
        {
            return Console.WindowWidth > 0 ? Console.WindowWidth : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static readonly string[] AllKeys =["outdated", "snapshot", "order", "lock-blocks", "lock-breaks", "lock-warning", "lock-check", "model"];

    /// <summary>Keys as produced by <see cref="PrCheckRenderers.FailOnKey"/>. "any" is everything except lock-check.</summary>
    public static HashSet<string> ParseFailOn(string? value)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var key = part.ToLowerInvariant();
            if (key == "any")
            {
                result.UnionWith(AllKeys.Where(k => k != "lock-check"));
            }
            else if (AllKeys.Contains(key))
            {
                result.Add(key);
            }
            else
            {
                throw new RowLockUsageException($"Unknown --fail-on value '{part}'. Use a comma-separated list of: {string.Join(", ", AllKeys)}, any.");
            }
        }

        return result;
    }

    /// <summary>The provider, if every environment in rowlock.json uses the same one.</summary>
    private static DatabaseProvider? ProviderFromConfig(ConfigFile? config)
    {
        var providers = config?.Environments
            .Select(e => e.Entry.Provider is null ? (DatabaseProvider?)null : OptionParsers.ParseProvider(e.Entry.Provider, "rowlock.json"))
            .Distinct()
            .ToList();
        return providers is { Count: 1 } ? providers[0] : null;
    }
}
