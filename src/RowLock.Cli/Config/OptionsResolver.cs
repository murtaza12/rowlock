using RowLock.Core;

namespace RowLock.Cli.Config;

/// <summary>Raw values from the command line; null means "not given".</summary>
public sealed record CliValues(
    string? Project = null,
    string? Context = null,
    string? MigrationsFolder = null,
    IReadOnlyList<string>? Env = null,
    string? Format = null,
    string? FailOn = null,
    string? HistorySchema = null,
    string? HistoryTable = null);

public static class OptionsResolver
{
    /// <summary>
    /// CLI flags win over rowlock.json. If any --env is given, those are the environments
    /// (the config file's environments are ignored), so a CI job reads exactly what it lists.
    /// </summary>
    public static StatusOptions Resolve(CliValues cli, ConfigFile? config, string currentDirectory)
    {
        var format = OptionParsers.ParseFormat(cli.Format);
        var failOn = OptionParsers.ParseFailOn(cli.FailOn);

        var project = cli.Project is not null
            ? Path.GetFullPath(cli.Project, currentDirectory)
            : Path.GetFullPath(config?.Project ?? ".", config?.Directory ?? currentDirectory);

        var migrationsFolder = cli.MigrationsFolder ?? config?.MigrationsFolder ?? "Migrations";
        var context = cli.Context ?? config?.Context;

        var environments = cli.Env is { Count: > 0 }
            ? FromFlags(cli.Env, cli)
            : FromConfig(config, cli);

        if (environments.Count == 0)
        {
            throw new RowLockUsageException(
                "No environments to check. Add them to rowlock.json under \"environments\", or pass --env name=provider:ENV_VAR (for example --env dev=sqlserver:ROWLOCK_DEV).");
        }

        var duplicate = environments.GroupBy(e => e.Label, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new RowLockUsageException($"Environment '{duplicate.Key}' is listed more than once. Give each environment a unique name and label.");
        }

        return new StatusOptions(project, migrationsFolder, context, environments, format, failOn);
    }

    private static List<ResolvedEnvironment> FromFlags(IReadOnlyList<string> specs, CliValues cli) =>
        specs.Select(spec =>
        {
            var (name, provider, envVar) = OptionParsers.ParseEnvSpec(spec);
            return new ResolvedEnvironment(name, name, provider, envVar, cli.HistorySchema, cli.HistoryTable);
        }).ToList();

    private static List<ResolvedEnvironment> FromConfig(ConfigFile? config, CliValues cli)
    {
        if (config is null)
        {
            return [];
        }

        var file = Path.GetFileName(config.Path);
        return config.Environments.Select(e =>
        {
            var where = $"{file}: environment '{e.Name}'";
            if (!OptionParsers.IsValidEnvironmentName(e.Name))
            {
                throw new RowLockUsageException($"{file}: environment name '{e.Name}' is not valid. Use letters, digits, '-', '_' or '.'.");
            }

            var provider = OptionParsers.ParseProvider(e.Entry.Provider, where);
            OptionParsers.ValidateEnvVarName(e.Entry.ConnectionStringEnv, $"{where}, connectionStringEnv");

            return new ResolvedEnvironment(
                e.Name,
                string.IsNullOrWhiteSpace(e.Entry.Label) ? e.Name : e.Entry.Label.Trim(),
                provider,
                e.Entry.ConnectionStringEnv!,
                cli.HistorySchema ?? e.Entry.HistorySchema,
                cli.HistoryTable ?? e.Entry.HistoryTable);
        }).ToList();
    }
}
