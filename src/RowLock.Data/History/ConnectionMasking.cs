using System.Text.RegularExpressions;

namespace RowLock.Data.History;

/// <summary>Keeps connection strings and passwords out of anything RowLock prints.</summary>
public static partial class ConnectionMasking
{
    /// <summary>"server 'x', database 'y'": the only parts of a connection string RowLock ever shows.</summary>
    public static string Describe(string? server, string? database) =>
        $"server '{(string.IsNullOrWhiteSpace(server) ? "?" : server)}', database '{(string.IsNullOrWhiteSpace(database) ? "?" : database)}'";

    /// <summary>Removes the connection string, the password and any <c>password=…</c> fragment from a message.</summary>
    public static string Scrub(string message, string connectionString, string? password)
    {
        var result = message;
        if (!string.IsNullOrEmpty(connectionString))
        {
            result = result.Replace(connectionString, "***", StringComparison.Ordinal);
        }

        if (!string.IsNullOrEmpty(password))
        {
            result = result.Replace(password, "***", StringComparison.Ordinal);
        }

        return PasswordFragment().Replace(result, "$1=***");
    }

    public const string UnparsableConnectionString =
        "The connection string could not be parsed. Check the value of the environment variable that holds it.";

    [GeneratedRegex(@"(?i)\b(password|pwd)\s*=\s*(""[^""]*""|'[^']*'|[^;]*)")]
    private static partial Regex PasswordFragment();
}
