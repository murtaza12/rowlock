using RowLock.Cli.Config;
using RowLock.Core;
using RowLock.Core.History;

namespace RowLock.Cli.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rowlock-cfg-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string WriteConfig(string json, string dir = "")
    {
        var path = Path.Combine(_root, dir, ConfigFile.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    private const string BriefExample = """
        {
          // comments and trailing commas are fine
          "project": "src/Orders.Api",
          "context": "AppDbContext",
          "migrationsFolder": "Migrations",
          "environments": {
            "dev":     { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_DEV" },
            "staging": { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_STAGING" },
            "uat":     { "provider": "sqlserver", "connectionStringEnv": "ROWLOCK_UAT", "label": "UAT" },
            "prod":    { "provider": "postgres",  "connectionStringEnv": "ROWLOCK_PROD", "label": "Production", "historySchema": "ef" },
          },
        }
        """;

    [Fact]
    public void Loads_the_brief_example_in_file_order_with_paths_relative_to_the_config()
    {
        var config = ConfigFile.Load(WriteConfig(BriefExample));
        var options = OptionsResolver.Resolve(new CliValues(), config, currentDirectory: Path.GetTempPath());

        Assert.Equal(Path.Combine(_root, "src", "Orders.Api"), options.ProjectPath);
        Assert.Equal("AppDbContext", options.Context);
        Assert.Equal(["dev", "staging", "uat", "prod"], options.Environments.Select(e => e.Name));
        Assert.Equal(["dev", "staging", "UAT", "Production"], options.Environments.Select(e => e.Label));
        Assert.Equal(DatabaseProvider.Postgres, options.Environments[3].Provider);
        Assert.Equal("ef", options.Environments[3].HistorySchema);
        Assert.Equal("ROWLOCK_PROD", options.Environments[3].ConnectionStringEnv);
    }

    [Fact]
    public void Env_flags_replace_config_environments_and_cli_paths_are_relative_to_cwd()
    {
        var config = ConfigFile.Load(WriteConfig(BriefExample));
        var cwd = Path.Combine(_root, "elsewhere");

        var options = OptionsResolver.Resolve(
            new CliValues(Project: "api", Env: ["ci=postgres:PG_CS"], HistoryTable: "Hist", Format: "json", FailOn: "gap"),
            config, cwd);

        var env = Assert.Single(options.Environments);
        Assert.Equal(("ci", DatabaseProvider.Postgres, "PG_CS", "Hist"), (env.Name, env.Provider, env.ConnectionStringEnv, env.HistoryTable));
        Assert.Equal(Path.Combine(cwd, "api"), options.ProjectPath);
        Assert.Equal(OutputFormat.Json, options.Format);
        Assert.Equal(FailOn.Gap, options.FailOn);
    }

    [Fact]
    public void Without_config_or_flags_there_is_nothing_to_check()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => OptionsResolver.Resolve(new CliValues(), null, _root));

        Assert.Contains("No environments to check", ex.Message);
    }

    [Theory]
    [InlineData("connectionString")]
    [InlineData("ConnectionString")]
    [InlineData("password")]
    public void Secrets_in_config_are_rejected_without_echoing_them(string key)
    {
        var path = WriteConfig($$"""
            { "environments": { "dev": { "provider": "sqlserver", "{{key}}": "Server=x;Password=hunter2" } } }
            """);

        var ex = Assert.Throws<RowLockUsageException>(() => ConfigFile.Load(path));

        Assert.Contains("Never put connection strings or passwords in rowlock.json", ex.Message);
        Assert.DoesNotContain("hunter2", ex.Message);
    }

    [Fact]
    public void Connection_string_in_connectionStringEnv_is_rejected()
    {
        var config = ConfigFile.Load(WriteConfig("""
            { "environments": { "dev": { "provider": "sqlserver", "connectionStringEnv": "Server=x;Password=hunter2" } } }
            """));

        var ex = Assert.Throws<RowLockUsageException>(() => OptionsResolver.Resolve(new CliValues(), config, _root));

        Assert.Contains("looks like a connection string", ex.Message);
        Assert.DoesNotContain("hunter2", ex.Message);
    }

    [Fact]
    public void Unknown_setting_is_rejected_so_typos_are_caught()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => ConfigFile.Load(WriteConfig("""{ "projct": "src/Api" }""")));

        Assert.Contains("doesn't know", ex.Message);
    }

    [Fact]
    public void Invalid_json_names_the_line()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => ConfigFile.Load(WriteConfig("{\n  \"project\": \n}")));

        Assert.Contains("not valid JSON", ex.Message);
        Assert.Contains("line", ex.Message);
    }

    [Fact]
    public void Duplicate_labels_are_rejected()
    {
        var config = ConfigFile.Load(WriteConfig("""
            { "environments": {
                "prod":  { "provider": "sqlserver", "connectionStringEnv": "A", "label": "Production" },
                "prod2": { "provider": "sqlserver", "connectionStringEnv": "B", "label": "production" } } }
            """));

        Assert.Throws<RowLockUsageException>(() => OptionsResolver.Resolve(new CliValues(), config, _root));
    }

    [Fact]
    public void Find_searches_parents_but_stops_at_the_git_root()
    {
        Directory.CreateDirectory(Path.Combine(_root, "repo", ".git"));
        var expected = WriteConfig("{}", "repo");
        var deep = Directory.CreateDirectory(Path.Combine(_root, "repo", "src", "Api")).FullName;

        Assert.Equal(expected, ConfigFile.Find(deep));

        WriteConfig("{}"); // above the repo: must not be picked up
        File.Delete(expected);
        Assert.Null(ConfigFile.Find(deep));
    }
}
