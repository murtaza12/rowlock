using Microsoft.Data.SqlClient;
using RowLock.Core.History;
using RowLock.Core.Status;
using RowLock.Data.History;
using Testcontainers.MsSql;

namespace RowLock.Integration.Tests.History;

public sealed class SqlServerFixture : IAsyncLifetime
{
    public MsSqlContainer Container { get; } = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    /// <summary>Creates a fresh database (test setup only; RowLock itself never runs DDL).</summary>
    public async Task<string> CreateDatabaseAsync(params string[] setupSql)
    {
        var name = "rl_" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync(Container.GetConnectionString(), $"CREATE DATABASE [{name}]");

        var cs = new SqlConnectionStringBuilder(Container.GetConnectionString()) { InitialCatalog = name }.ConnectionString;
        foreach (var sql in setupSql)
        {
            await ExecAsync(cs, sql);
        }

        return cs;
    }

    private static async Task ExecAsync(string cs, string sql)
    {
        await using var c = new SqlConnection(cs);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed class SqlServerHistoryReaderTests(SqlServerFixture db) : IClassFixture<SqlServerFixture>
{
    private const string CreateEfHistory = """
        CREATE TABLE [dbo].[__EFMigrationsHistory] (
            [MigrationId] nvarchar(150) NOT NULL CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY,
            [ProductVersion] nvarchar(32) NOT NULL)
        """;

    private readonly SqlServerHistoryReader _reader = new();

    [Fact]
    public async Task Reads_applied_migration_ids()
    {
        var cs = await db.CreateDatabaseAsync(CreateEfHistory, """
            INSERT INTO [dbo].[__EFMigrationsHistory] VALUES
              ('20261002101500_InitialCreate', '8.0.11'),
              ('20261018143000_AddCustomers', '8.0.11'),
              ('20261121083000_HotfixOrderStatusLength', '8.0.11')
            """);

        var h = await _reader.ReadAsync(new EnvironmentTarget("prod", DatabaseProvider.SqlServer, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Read, h.State);
        Assert.Equal(
            ["20261002101500_InitialCreate", "20261018143000_AddCustomers", "20261121083000_HotfixOrderStatusLength"],
            h.AppliedIds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Empty_history_table_reads_as_no_migrations()
    {
        var cs = await db.CreateDatabaseAsync(CreateEfHistory);

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.SqlServer, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Read, h.State);
        Assert.Empty(h.AppliedIds);
    }

    [Fact]
    public async Task Missing_history_table_is_not_an_error()
    {
        var cs = await db.CreateDatabaseAsync();

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.SqlServer, cs), CancellationToken.None);

        Assert.Equal(HistoryState.NoHistoryTable, h.State);
    }

    [Fact]
    public async Task Missing_custom_schema_is_not_an_error()
    {
        var cs = await db.CreateDatabaseAsync(CreateEfHistory);

        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.SqlServer, cs, "nope"), CancellationToken.None);

        Assert.Equal(HistoryState.NoHistoryTable, h.State);
    }

    [Fact]
    public async Task Custom_schema_and_table_name()
    {
        var cs = await db.CreateDatabaseAsync(
            "CREATE SCHEMA [ef]",
            "CREATE TABLE [ef].[Migrations History] ([MigrationId] nvarchar(150) NOT NULL PRIMARY KEY, [ProductVersion] nvarchar(32) NOT NULL)",
            "INSERT INTO [ef].[Migrations History] VALUES ('20261002101500_InitialCreate', '8.0.11')");

        var h = await _reader.ReadAsync(
            new EnvironmentTarget("dev", DatabaseProvider.SqlServer, cs, "ef", "Migrations History"), CancellationToken.None);

        Assert.Equal(["20261002101500_InitialCreate"], h.AppliedIds);
    }

    [Fact]
    public async Task Wrong_password_is_unreachable_and_masked()
    {
        var cs = new SqlConnectionStringBuilder(await db.CreateDatabaseAsync()) { Password = "Wr0ng-P@ss-xyz" }.ConnectionString;

        var h = await _reader.ReadAsync(new EnvironmentTarget("prod", DatabaseProvider.SqlServer, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Unreachable, h.State);
        Assert.Contains("database 'rl_", h.UnreachableReason);
        Assert.DoesNotContain("Wr0ng-P@ss-xyz", h.UnreachableReason);
        Assert.DoesNotContain(db.Container.GetConnectionString(), h.UnreachableReason);
    }

    [Fact]
    public async Task Missing_database_is_unreachable()
    {
        var cs = new SqlConnectionStringBuilder(db.Container.GetConnectionString()) { InitialCatalog = "does_not_exist" }.ConnectionString;

        var h = await _reader.ReadAsync(new EnvironmentTarget("uat", DatabaseProvider.SqlServer, cs), CancellationToken.None);

        Assert.Equal(HistoryState.Unreachable, h.State);
        Assert.Contains("database 'does_not_exist'", h.UnreachableReason);
    }

    [Fact]
    public async Task Garbage_connection_string_is_unreachable_without_echoing_it()
    {
        var h = await _reader.ReadAsync(new EnvironmentTarget("dev", DatabaseProvider.SqlServer, "this is not=a;valid;;=x pw=hunter2"), CancellationToken.None);

        Assert.Equal(HistoryState.Unreachable, h.State);
        Assert.DoesNotContain("hunter2", h.UnreachableReason);
    }

    [Fact]
    public async Task One_dead_server_does_not_stop_the_others()
    {
        var good = await db.CreateDatabaseAsync(CreateEfHistory, "INSERT INTO [dbo].[__EFMigrationsHistory] VALUES ('20261002101500_InitialCreate', '8.0.11')");
        const string dead = "Server=tcp:127.0.0.1,1;Database=Orders;User Id=sa;Password=hunter2;TrustServerCertificate=True";

        var results = await new EnvironmentsReader([_reader], TimeSpan.FromSeconds(5)).ReadAllAsync(
        [
            new EnvironmentTarget("dev", DatabaseProvider.SqlServer, good),
            new EnvironmentTarget("prod", DatabaseProvider.SqlServer, dead),
        ]);

        Assert.Equal(HistoryState.Read, results[0].State);
        Assert.Equal(HistoryState.Unreachable, results[1].State);
        Assert.DoesNotContain("hunter2", results[1].UnreachableReason);
    }
}
