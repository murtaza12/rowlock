using Microsoft.Data.SqlClient;
using RowLock.Core.History;
using RowLock.Core.Status;

namespace RowLock.Data.History;

/// <summary>Reads <c>SELECT [MigrationId] FROM [schema].[table]</c>. That is the only statement it sends.</summary>
public sealed class SqlServerHistoryReader : IHistoryReader
{
    private const int InvalidObjectName = 208;
    private const string DefaultApplicationName = "Core Microsoft SqlClient Data Provider";

    public DatabaseProvider Provider => DatabaseProvider.SqlServer;

    public static string BuildQuery(string schema, string table) => $"SELECT [MigrationId] FROM {Quote(schema)}.{Quote(table)}";

    public async Task<EnvironmentHistory> ReadAsync(EnvironmentTarget target, CancellationToken cancellationToken)
    {
        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(target.ConnectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return EnvironmentHistory.Unreachable(target.Name, ConnectionMasking.UnparsableConnectionString);
        }

        // No pooling: one connection, no sp_reset_connection calls on the server.
        builder.Pooling = false;
        builder.Enlist = false;
        if (builder.ApplicationName == DefaultApplicationName)
        {
            builder.ApplicationName = "RowLock";
        }

        var where = ConnectionMasking.Describe(builder.DataSource, builder.InitialCatalog);

        try
        {
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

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
            // SqlClient reports cancellation as SqlException("Operation cancelled by user"); normalise it.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (SqlException ex) when (ex.Number == InvalidObjectName)
        {
            return EnvironmentHistory.NoHistoryTable(target.Name);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or ArgumentException)
        {
            var message = ConnectionMasking.Scrub(ex.Message, target.ConnectionString, builder.Password);
            var hint = message.Contains("certificate", StringComparison.OrdinalIgnoreCase)
                ? " If this is a dev server with a self-signed certificate, add TrustServerCertificate=True to its connection string."
                : string.Empty;
            return EnvironmentHistory.Unreachable(target.Name, $"Could not read {where}: {message}{hint}");
        }
    }

    private static string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
