using RowLock.Core;
using RowLock.Data.Migrations;

namespace RowLock.Integration.Tests.Migrations;

public sealed class FileSystemMigrationSourceTests : IDisposable
{
    private readonly string _project = Directory.CreateTempSubdirectory("rowlock-fs-").FullName;

    public void Dispose() => Directory.Delete(_project, recursive: true);

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_project, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Designer(string id, string context = "AppDbContext") => $$"""
        [DbContext(typeof({{context}}))]
        [Migration("{{id}}")]
        partial class M { }
        """;

    [Fact]
    public void Finds_designer_files_recursively_and_ignores_other_files()
    {
        Write("Migrations/20261002101500_InitialCreate.Designer.cs", Designer("20261002101500_InitialCreate"));
        Write("Migrations/20261002101500_InitialCreate.cs", "partial class M { }");
        Write("Migrations/AppDbContextModelSnapshot.cs", "[DbContext(typeof(AppDbContext))] partial class S { }");
        Write("Migrations/SqlServer/20261018143000_AddCustomers.Designer.cs", Designer("20261018143000_AddCustomers"));
        Write("Migrations/obj/20261099000000_Stale.Designer.cs", Designer("20261099000000_Stale"));

        var discovery = new FileSystemMigrationSource(_project).Discover();

        Assert.Equal(
            ["Migrations/20261002101500_InitialCreate.Designer.cs", "Migrations/SqlServer/20261018143000_AddCustomers.Designer.cs"],
            discovery.Migrations.Select(m => m.FilePath).Order(StringComparer.Ordinal));
        Assert.Empty(discovery.Warnings);
    }

    [Fact]
    public void Accepts_a_csproj_path_and_a_custom_migrations_folder()
    {
        Write("Orders.Api.csproj", "<Project />");
        Write("Data/Migrations/20261002101500_InitialCreate.Designer.cs", Designer("20261002101500_InitialCreate"));

        var discovery = new FileSystemMigrationSource(Path.Combine(_project, "Orders.Api.csproj"), "Data/Migrations").Discover();

        Assert.Equal("20261002101500_InitialCreate", Assert.Single(discovery.Migrations).Id);
    }

    [Fact]
    public void Missing_migrations_folder_fails_with_next_step()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => new FileSystemMigrationSource(_project).Discover());

        Assert.Contains("Migrations folder not found", ex.Message);
        Assert.Contains("--migrations-folder", ex.Message);
    }

    [Fact]
    public void Missing_project_fails_with_next_step()
    {
        var ex = Assert.Throws<RowLockUsageException>(() =>
            new FileSystemMigrationSource(Path.Combine(_project, "nope")).Discover());

        Assert.Contains("Project not found", ex.Message);
    }
}
