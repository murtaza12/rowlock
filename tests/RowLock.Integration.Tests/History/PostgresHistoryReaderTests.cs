using Npgsql;
using RowLock.Core.History;
using RowLock.Core.Status;
using RowLock.Data.History;
using Testcontainers.PostgreSql;

namespace RowLock.Integration.Tests.History;

public sealed class PostgresFixture : IAsyncLifetime
{
    // Log every statement, prefixed with the client's application_name, so tests can prove
    // RowLock sends nothing but its one SELECT.
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "log_statement=all", "-c", "log_line_prefix=[%a] ")
        .Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    /// <summary>Creates a fresh database (test setup only; RowLock itself never runs DDL).</summary>
    public async Task<string> CreateDatabaseAsync(params string[] setupSql)
    {
        var name = "rl_" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync(Container.GetConnectionString(), $"CREATE DATABASE {name}");

        var cs = new NpgsqlConnectionStringBuilder(Container.GetConnectionString()) { Database = name, ApplicationName = "setup" }.ConnectionString;
        foreach (var sql in setupSql)
        {
            await ExecAsync(cs, sql);
        }

        return new NpgsqlConnectionStringBuilder(cs) { ApplicationName = null }.ConnectionString;
    }

    private static async Task ExecAsync(string cs, string sql)
    {
        await using var c = new NpgsqlConnection(cs);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed class PostgresHistoryReaderTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    private const string CreateEfHistory = """
        CREATE TABLE "__EFMigrationsHistory" (
            "MigrationId" character varying(150) NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
            "ProductVersion" character varying(32) NOT NULL)
        """;

    private readonly PostgresHistoryReader _reader = new();

    [Fact]
    public async Task Reads_applied_migration_ids()
    {
        var cs = await db.CreateDatabaseAsync(CreateEfHistory, """
            INSERT INTO "__EFMigrationsHistory" VALUES
              ('20261002101500_InitialCreate', '8.0.11'),
              ('20261125170000_TempIndexTest', '8.0.11')
            """);

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.Postgres, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Read, h.State);
        Assert.Equal(["20261002101500_InitialCreate", "20261125170000_TempIndexTest"], h.AppliedIds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Sends_only_the_single_select_statement()
    {
        var appName = "RowLockTest" + Guid.NewGuid().ToString("N")[..8];
        var cs = new NpgsqlConnectionStringBuilder(await db.CreateDatabaseAsync(CreateEfHistory)) { ApplicationName = appName }.ConnectionString;

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.Postgres, cs), CancellationToken.None);
        Assert.Equal(HistoryState.Read, h.State);

        // Postgres writes the log asynchronously; give it a moment.
        List<string> statements = [];
        var log = string.Empty;
        for (var i = 0; i < 20 && statements.Count == 0; i++)
        {
            await Task.Delay(250);
            var (stdout, stderr) = await db.Container.GetLogsAsync();
            log = stdout + "\n" + stderr;
            statements = log
                .Split('\n')
                .Select(l => l.TrimEnd('\r'))
                // Lines look like "<docker timestamp> [app] LOG:  execute <unnamed>: SELECT ...".
                .Select(l => l.IndexOf($"[{appName}] LOG:", StringComparison.Ordinal) is var at and >= 0 ? l[(at + appName.Length + 7)..] : null)
                .OfType<string>()
                .Select(l => l[(l.IndexOf(':') + 1)..].Trim())
                .ToList();
        }

        Assert.True(statements.Count == 1, $"Expected exactly one statement from {appName}. Log tail:\n{string.Join('\n', log.Split('\n').TakeLast(15))}");
        var only = statements[0];
        Assert.Equal("SELECT \"MigrationId\" FROM \"public\".\"__EFMigrationsHistory\"", only);
    }

    [Fact]
    public async Task Missing_history_table_is_not_an_error()
    {
        var cs = await db.CreateDatabaseAsync();

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.Postgres, cs), CancellationToken.None);

        Assert.Equal(HistoryState.NoHistoryTable, h.State);
    }

    [Fact]
    public async Task Missing_custom_schema_is_not_an_error()
    {
        var cs = await db.CreateDatabaseAsync(CreateEfHistory);

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.Postgres, cs, "nope"), CancellationToken.None);

        Assert.Equal(HistoryState.NoHistoryTable, h.State);
    }

    [Fact]
    public async Task Custom_schema_and_table_name()
    {
        var cs = await db.CreateDatabaseAsync(
            "CREATE SCHEMA ef",
            """CREATE TABLE ef."MigrationsHistory" ("MigrationId" varchar(150) PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL)""",
            """INSERT INTO ef."MigrationsHistory" VALUES ('20261002101500_InitialCreate', '8.0.11')""");

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.Postgres, cs, "ef", "MigrationsHistory"), CancellationToken.None);

        Assert.Equal(["20261002101500_InitialCreate"], h.AppliedIds);
    }

    [Fact]
    public async Task Wrong_password_is_unreachable_and_masked()
    {
        var cs = new NpgsqlConnectionStringBuilder(await db.CreateDatabaseAsync()) { Password = "Wr0ng-P@ss-xyz" }.ConnectionString;

        var h = await _reader.ReadAsync(new EnvironmentTarget("prod", DatabaseProvider.Postgres, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Unreachable, h.State);
        Assert.Contains("database 'rl_", h.UnreachableReason);
        Assert.DoesNotContain("Wr0ng-P@ss-xyz", h.UnreachableReason);
    }

    [Fact]
    public async Task Missing_database_is_unreachable()
    {
        var cs = new NpgsqlConnectionStringBuilder(db.Container.GetConnectionString()) { Database = "does_not_exist" }.ConnectionString;

        var h = await _reader.ReadAsync(new EnvironmentTarget("uat", DatabaseProvider.Postgres, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Unreachable, h.State);
        Assert.Contains("database 'does_not_exist'", h.UnreachableReason);
    }
}
