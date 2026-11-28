using RowLock.Cli.Config;
using RowLock.Core;
using RowLock.Core.History;

namespace RowLock.Cli.Tests;

public class OptionParsersTests
{
    [Theory]
    [InlineData("dev=sqlserver:ROWLOCK_DEV", "dev", DatabaseProvider.SqlServer, "ROWLOCK_DEV")]
    [InlineData("prod=postgres:ROWLOCK_PROD", "prod", DatabaseProvider.Postgres, "ROWLOCK_PROD")]
    [InlineData("uat=PostgreSQL:_X1", "uat", DatabaseProvider.Postgres, "_X1")]
    public void Parses_env_spec(string spec, string name, DatabaseProvider provider, string envVar)
    {
        Assert.Equal((name, provider, envVar), OptionParsers.ParseEnvSpec(spec));
    }

    [Theory]
    [InlineData("dev=sqlserver:Server=prod;Password=hunter2")]
    [InlineData("dev=sqlserver:Host=x;Password=hunter2")]
    public void Rejects_a_connection_string_without_echoing_it(string spec)
    {
        var ex = Assert.Throws<RowLockUsageException>(() => OptionParsers.ParseEnvSpec(spec));

        Assert.Contains("looks like a connection string", ex.Message);
        Assert.DoesNotContain("hunter2", ex.Message);
    }

    [Fact]
    public void Rejects_a_spec_without_a_name_without_echoing_it()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => OptionParsers.ParseEnvSpec("Server=x;Password=hunter2"));

        Assert.DoesNotContain("hunter2", ex.Message);
        Assert.Contains("name=provider:ENV_VAR", ex.Message);
    }

    [Theory]
    [InlineData("dev=ROWLOCK_DEV", "missing the provider")]
    [InlineData("dev=oracle:ROWLOCK_DEV", "unknown provider 'oracle'")]
    [InlineData("dev=sqlserver:", "variable name is missing")]
    [InlineData("dev=sqlserver:1BAD", "not valid")]
    public void Explains_bad_env_specs(string spec, string expected)
    {
        Assert.Contains(expected, Assert.Throws<RowLockUsageException>(() => OptionParsers.ParseEnvSpec(spec)).Message);
    }

    [Theory]
    [InlineData(null, FailOn.None)]
    [InlineData("", FailOn.None)]
    [InlineData("not-in-code,gap", FailOn.NotInCode | FailOn.Gap)]
    [InlineData(" behind , unreachable ", FailOn.Behind | FailOn.Unreachable)]
    [InlineData("any", FailOn.NotInCode | FailOn.Gap | FailOn.Behind)]
    public void Parses_fail_on(string? value, FailOn expected)
    {
        Assert.Equal(expected, OptionParsers.ParseFailOn(value));
    }

    [Fact]
    public void Unknown_fail_on_lists_valid_values()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => OptionParsers.ParseFailOn("gaps"));

        Assert.Contains("not-in-code, gap, behind, unreachable, any", ex.Message);
    }

    [Theory]
    [InlineData(null, OutputFormat.Table)]
    [InlineData("JSON", OutputFormat.Json)]
    [InlineData("md", OutputFormat.Markdown)]
    public void Parses_format(string? value, OutputFormat expected)
    {
        Assert.Equal(expected, OptionParsers.ParseFormat(value));
    }

    [Fact]
    public void Unknown_format_fails()
    {
        Assert.Throws<RowLockUsageException>(() => OptionParsers.ParseFormat("yaml"));
    }
}
