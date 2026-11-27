using RowLock.Data.History;

namespace RowLock.Integration.Tests.History;

public class MaskingAndQueryTests
{
    [Theory]
    [InlineData("Login failed. Password=hunter2;Server=x", "Login failed. Password=***;Server=x")]
    [InlineData("pwd = 'a;b' rest", "pwd=*** rest")]
    [InlineData("PASSWORD=\"q\"", "PASSWORD=***")]
    public void Scrub_removes_password_fragments(string message, string expected)
    {
        Assert.Equal(expected, ConnectionMasking.Scrub(message, "unrelated", null));
    }

    [Fact]
    public void Scrub_removes_whole_connection_string_and_bare_password()
    {
        const string cs = "Host=db;Username=app;Password=s3cr3t!";
        var scrubbed = ConnectionMasking.Scrub($"failed for {cs}; also s3cr3t! leaked", cs, "s3cr3t!");

        Assert.DoesNotContain("s3cr3t!", scrubbed);
        Assert.DoesNotContain("Username=app", scrubbed);
    }

    [Fact]
    public void Describe_shows_only_server_and_database()
    {
        Assert.Equal("server 'prod-sql', database 'Orders'", ConnectionMasking.Describe("prod-sql", "Orders"));
        Assert.Equal("server '?', database '?'", ConnectionMasking.Describe(null, ""));
    }

    [Fact]
    public void SqlServer_query_is_the_single_documented_select_with_escaped_identifiers()
    {
        Assert.Equal("SELECT [MigrationId] FROM [dbo].[__EFMigrationsHistory]", SqlServerHistoryReader.BuildQuery("dbo", "__EFMigrationsHistory"));
        Assert.Equal("SELECT [MigrationId] FROM [ef]].x].[t]", SqlServerHistoryReader.BuildQuery("ef].x", "t"));
    }

    [Fact]
    public void Postgres_query_is_the_single_documented_select_with_escaped_identifiers()
    {
        Assert.Equal("SELECT \"MigrationId\" FROM \"public\".\"__EFMigrationsHistory\"", PostgresHistoryReader.BuildQuery("public", "__EFMigrationsHistory"));
        Assert.Equal("SELECT \"MigrationId\" FROM \"a\"\"b\".\"t\"", PostgresHistoryReader.BuildQuery("a\"b", "t"));
    }
}
