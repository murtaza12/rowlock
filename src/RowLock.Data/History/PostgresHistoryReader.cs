using Npgsql;
using RowLock.Core.History;
using RowLock.Core.Status;

namespace RowLock.Data.History;

/// <summary>Reads <c>SELECT "MigrationId" FROM "schema"."table"</c>. That is the only statement it sends.</summary>
public sealed class PostgresHistoryReader : IHistoryReader
{
    private const string UndefinedTable = "42P01";
    private const string InvalidSchemaName = "3F000";

    public DatabaseProvider Provider => DatabaseProvider.Postgres;

    public static string BuildQuery(string schema, string table) => $"SELECT \"MigrationId\" FROM {Quote(schema)}.{Quote(table)}";

    public async Task<EnvironmentHistory> ReadAsync(EnvironmentTarget target, CancellationToken cancellationToken)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(target.ConnectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return EnvironmentHistory.Unreachable(target.Name, ConnectionMasking.UnparsableConnectionString);
        }

        // No pooling (no DISCARD ALL) and no type loading (no pg_type queries on connect),
        // so our SELECT is the only statement the server sees.
        builder.Pooling = false;
        builder.Enlist = false;
        builder.ApplicationName ??= "RowLock";

        var where = ConnectionMasking.Describe(builder.Host, builder.Database);

        try
        {
            var dataSourceBuilder = new NpgsqlDataSourceBuilder(builder.ConnectionString);
            dataSourceBuilder.ConfigureTypeLoading(t => t.EnableTypeLoading(false));
            await using var dataSource = dataSourceBuilder.Build();
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            command.CommandText = BuildQuery(target.HistorySchema, target.HistoryTable);
            command.CommandTimeout = (int)EnvironmentsReader.DefaultTimeout.TotalSeconds;

            var ids = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.GetString(0));
            }

            return EnvironmentHistory.Applied(target.Name, ids);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState is UndefinedTable or InvalidSchemaName)
        {
            return EnvironmentHistory.NoHistoryTable(target.Name);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or ArgumentException or TimeoutException)
        {
            var message = ConnectionMasking.Scrub(ex.Message, target.ConnectionString, builder.Password);
            return EnvironmentHistory.Unreachable(target.Name, $"Could not read {where}: {message}");
        }
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
