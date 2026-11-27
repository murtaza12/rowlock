using System.Diagnostics;
using RowLock.Core.History;
using RowLock.Core.Status;

namespace RowLock.Core.Tests.History;

public class EnvironmentsReaderTests
{
    private const string Secret = "Server=prod;Database=Orders;User Id=sa;Password=hunter2";

    private sealed class FakeReader(DatabaseProvider provider, Func<EnvironmentTarget, CancellationToken, Task<EnvironmentHistory>> read) : IHistoryReader
    {
        public DatabaseProvider Provider => provider;

        public Task<EnvironmentHistory> ReadAsync(EnvironmentTarget target, CancellationToken cancellationToken) => read(target, cancellationToken);
    }

    private static EnvironmentTarget Target(string name, DatabaseProvider p = DatabaseProvider.SqlServer) => new(name, p, Secret);

    [Fact]
    public async Task Results_keep_target_order()
    {
        var reader = new FakeReader(DatabaseProvider.SqlServer, async (t, ct) =>
        {
            await Task.Delay(t.Name == "dev" ? 200 : 0, ct);
            return EnvironmentHistory.Applied(t.Name, [t.Name]);
        });

        var results = await new EnvironmentsReader([reader]).ReadAllAsync([Target("dev"), Target("prod")]);

        Assert.Equal(["dev", "prod"], results.Select(r => r.Name));
    }

    [Fact]
    public async Task Environments_are_read_in_parallel()
    {
        var reader = new FakeReader(DatabaseProvider.SqlServer, async (t, ct) =>
        {
            await Task.Delay(500, ct);
            return EnvironmentHistory.Applied(t.Name, []);
        });

        var sw = Stopwatch.StartNew();
        await new EnvironmentsReader([reader]).ReadAllAsync([Target("a"), Target("b"), Target("c"), Target("d")]);

        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(1500), $"Took {sw.Elapsed}");
    }

    [Fact]
    public async Task Slow_environment_times_out_without_blocking_others()
    {
        var reader = new FakeReader(DatabaseProvider.SqlServer, async (t, ct) =>
        {
            if (t.Name == "prod")
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return EnvironmentHistory.Applied(t.Name, ["x"]);
        });

        var results = await new EnvironmentsReader([reader], TimeSpan.FromMilliseconds(200)).ReadAllAsync([Target("dev"), Target("prod")]);

        Assert.Equal(HistoryState.Read, results[0].State);
        Assert.Equal(HistoryState.Unreachable, results[1].State);
        Assert.Equal("Timed out after 0 s.", results[1].UnreachableReason);
    }

    [Fact]
    public async Task Reader_that_ignores_cancellation_still_times_out()
    {
        var reader = new FakeReader(DatabaseProvider.SqlServer, async (t, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None);
            return EnvironmentHistory.Applied(t.Name, []);
        });

        var sw = Stopwatch.StartNew();
        var results = await new EnvironmentsReader([reader], TimeSpan.FromMilliseconds(200)).ReadAllAsync([Target("dev")]);

        Assert.Equal(HistoryState.Unreachable, results[0].State);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Default_timeout_reason_says_15_seconds()
    {
        Assert.Equal("Timed out after 15 s.", EnvironmentsReader.TimeoutReason(EnvironmentsReader.DefaultTimeout));
    }

    [Fact]
    public async Task Unexpected_exception_becomes_unreachable_without_echoing_its_message()
    {
        var reader = new FakeReader(DatabaseProvider.SqlServer, (_, _) => throw new InvalidOperationException($"boom {Secret}"));

        var result = (await new EnvironmentsReader([reader]).ReadAllAsync([Target("dev")])).Single();

        Assert.Equal(HistoryState.Unreachable, result.State);
        Assert.DoesNotContain("hunter2", result.UnreachableReason);
        Assert.Contains("InvalidOperationException", result.UnreachableReason);
    }

    [Fact]
    public async Task Provider_without_reader_is_unreachable()
    {
        var reader = new FakeReader(DatabaseProvider.SqlServer, (t, _) => Task.FromResult(EnvironmentHistory.Applied(t.Name, [])));

        var result = (await new EnvironmentsReader([reader]).ReadAllAsync([Target("pg", DatabaseProvider.Postgres)])).Single();

        Assert.Equal(HistoryState.Unreachable, result.State);
    }

    [Fact]
    public void Target_ToString_never_prints_the_connection_string()
    {
        Assert.DoesNotContain("hunter2", Target("prod").ToString());
    }

    [Theory]
    [InlineData(DatabaseProvider.SqlServer, "dbo")]
    [InlineData(DatabaseProvider.Postgres, "public")]
    public void Default_history_table_per_provider(DatabaseProvider provider, string schema)
    {
        var t = Target("dev", provider);

        Assert.Equal(schema, t.HistorySchema);
        Assert.Equal("__EFMigrationsHistory", t.HistoryTable);
    }
}
