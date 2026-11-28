using System.ComponentModel;
using RowLock.Cli.Config;
using RowLock.Core.History;
using RowLock.Data.History;
using RowLock.Data.Migrations;
using Spectre.Console;
using Spectre.Console.Cli;

namespace RowLock.Cli.Status;

public sealed class StatusSettings : CommandSettings
{
    [CommandOption("-p|--project <PATH>")]
    [Description("Folder or .csproj that contains the migrations. Default: \"project\" in rowlock.json, else the current folder.")]
    public string? Project { get; set; }

    [CommandOption("-c|--context <NAME>")]
    [Description("DbContext to check. Required when the project has migrations for more than one.")]
    public string? Context { get; set; }

    [CommandOption("--migrations-folder <PATH>")]
    [Description("Migrations folder, relative to the project. Default: Migrations.")]
    public string? MigrationsFolder { get; set; }

    [CommandOption("-e|--env <NAME=PROVIDER:ENV_VAR>")]
    [Description("Environment to check, e.g. dev=sqlserver:ROWLOCK_DEV. ENV_VAR is the NAME of the variable holding the connection string. Repeatable; replaces the environments in rowlock.json.")]
    public string[] Env { get; set; } = [];

    [CommandOption("-f|--format <FORMAT>")]
    [Description("table (default), json or markdown.")]
    public string? Format { get; set; }

    [CommandOption("--fail-on <KINDS>")]
    [Description("Exit 1 when any of these are found: not-in-code, gap, behind, unreachable, any. Comma-separated. Default: never fail.")]
    public string? FailOn { get; set; }

    [CommandOption("--config <PATH>")]
    [Description("Path to rowlock.json. Default: search the current folder and its parents up to the git root.")]
    public string? Config { get; set; }

    [CommandOption("--history-schema <NAME>")]
    [Description("History table schema for every environment. Default: dbo (SQL Server), public (PostgreSQL).")]
    public string? HistorySchema { get; set; }

    [CommandOption("--history-table <NAME>")]
    [Description("History table name for every environment. Default: __EFMigrationsHistory.")]
    public string? HistoryTable { get; set; }
}

[Description("Show which migrations each environment has applied, compared with your code.")]
public sealed class StatusCommand : AsyncCommand<StatusSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, StatusSettings settings, CancellationToken cancellationToken)
    {
        var cwd = Directory.GetCurrentDirectory();
        var configPath = settings.Config ?? ConfigFile.Find(cwd);
        var config = configPath is null ? null : ConfigFile.Load(configPath);

        var options = OptionsResolver.Resolve(
            new CliValues(settings.Project, settings.Context, settings.MigrationsFolder, settings.Env,
                settings.Format, settings.FailOn, settings.HistorySchema, settings.HistoryTable),
            config,
            cwd);

        var runner = new StatusRunner(
            o => new FileSystemMigrationSource(o.ProjectPath, o.MigrationsFolder),
            new EnvironmentsReader([new SqlServerHistoryReader(), new PostgresHistoryReader()]),
            Environment.GetEnvironmentVariable);

        var view = await runner.BuildAsync(options, cancellationToken).ConfigureAwait(false);

        // Redirected output (CI logs, files, pipes) has no width limit; Spectre would otherwise assume 80
        // columns and break cells mid-word.
        var console = AnsiConsole.Console;
        if (Console.IsOutputRedirected)
        {
            console.Profile.Width = 240;
        }

        StatusRunner.Render(view, options.Format, Console.Out, Console.Error, console);
        return ExitCodes.For(view.Report, options.FailOn);
    }
}
