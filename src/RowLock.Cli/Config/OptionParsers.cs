using System.Text.RegularExpressions;
using RowLock.Core;
using RowLock.Core.History;

namespace RowLock.Cli.Config;

public static partial class OptionParsers
{
    public static DatabaseProvider ParseProvider(string? value, string where) => value?.Trim().ToLowerInvariant() switch
    {
        "sqlserver" => DatabaseProvider.SqlServer,
        "postgres" or "postgresql" => DatabaseProvider.Postgres,
        null or "" => throw new RowLockUsageException($"{where}: provider is missing. Use sqlserver or postgres."),
        _ => throw new RowLockUsageException($"{where}: unknown provider '{value}'. Use sqlserver or postgres."),
    };

    public static string ProviderName(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.SqlServer => "sqlserver",
        DatabaseProvider.Postgres => "postgres",
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    public static OutputFormat ParseFormat(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "table" => OutputFormat.Table,
        "json" => OutputFormat.Json,
        "markdown" or "md" => OutputFormat.Markdown,
        _ => throw new RowLockUsageException($"Unknown --format '{value}'. Use table, json or markdown."),
    };

    public static FailOn ParseFailOn(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return FailOn.None;
        }

        var result = FailOn.None;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            result |= part.ToLowerInvariant() switch
            {
                "not-in-code" => FailOn.NotInCode,
                "gap" => FailOn.Gap,
                "behind" => FailOn.Behind,
                "unreachable" => FailOn.Unreachable,
                "any" => FailOn.NotInCode | FailOn.Gap | FailOn.Behind,
                _ => throw new RowLockUsageException(
                    $"Unknown --fail-on value '{part}'. Use a comma-separated list of: not-in-code, gap, behind, unreachable, any."),
            };
        }

        return result;
    }

    /// <summary>Parses <c>name=provider:ENV_VAR</c>.</summary>
    public static (string Name, DatabaseProvider Provider, string EnvVar) ParseEnvSpec(string spec)
    {
        const string Usage = "Use --env name=provider:ENV_VAR, for example --env dev=sqlserver:ROWLOCK_DEV.";

        var eq = spec.IndexOf('=');
        var name = eq > 0 ? spec[..eq].Trim() : string.Empty;
        if (!IsValidEnvironmentName(name))
        {
            // Don't echo the value: it may be a pasted connection string.
            throw new RowLockUsageException($"An --env value is not in the form name=provider:ENV_VAR. {Usage}");
        }

        var rest = spec[(eq + 1)..];
        var colon = rest.IndexOf(':');
        if (colon <= 0)
        {
            throw new RowLockUsageException($"--env for '{name}' is missing the provider or variable name. {Usage}");
        }

        var provider = ParseProvider(rest[..colon], $"--env {name}");
        var envVar = rest[(colon + 1)..].Trim();
        ValidateEnvVarName(envVar, $"--env {name}");
        return (name, provider, envVar);
    }

    public static bool IsValidEnvironmentName(string name) => EnvironmentNamePattern().IsMatch(name);

    /// <summary>Rejects anything that isn't a variable name, without ever echoing it.</summary>
    public static void ValidateEnvVarName(string? envVar, string where)
    {
        if (string.IsNullOrWhiteSpace(envVar))
        {
            throw new RowLockUsageException($"{where}: the environment variable name is missing.");
        }

        if (envVar.Contains('=') || envVar.Contains(';'))
        {
            throw new RowLockUsageException(
                $"{where}: this looks like a connection string. Put the connection string in an environment variable and pass the variable's NAME " +
                "(for example ROWLOCK_DEV), so the secret never lands in shell history or config files.");
        }

        if (!EnvVarPattern().IsMatch(envVar))
        {
            throw new RowLockUsageException($"{where}: the environment variable name is not valid. Use letters, digits and underscores, for example ROWLOCK_DEV.");
        }
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex EnvVarPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex EnvironmentNamePattern();
}
