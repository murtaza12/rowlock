using RowLock.Core.Migrations;

namespace RowLock.Core.Git;

/// <summary>Finds migrations and model snapshots as they are at one commit, without checking it out.</summary>
public sealed class GitMigrationSource(IGitClient git, string commit, string migrationsDirectory) : IMigrationSource
{
    private MigrationDiscovery? _discovery;

    public MigrationDiscovery Discover() => _discovery ??= Read();

    private MigrationDiscovery Read()
    {
        var files = MigrationFiles().Where(f => f.EndsWith(".Designer.cs", StringComparison.Ordinal)).ToList();
        var contents = git.ReadFiles(commit, files);

        var migrations = new List<CodeMigration>();
        var warnings = new List<DiscoveryWarning>();
        foreach (var file in files.Where(contents.ContainsKey))
        {
            var (found, problems) = DesignerFileParser.Parse(contents[file], file);
            migrations.AddRange(found);
            warnings.AddRange(problems);
        }

        return new MigrationDiscovery(migrations, warnings, migrationsDirectory);
    }

    /// <summary>Model snapshot files for <paramref name="contextName"/>.</summary>
    public IReadOnlyList<string> SnapshotFiles(string contextName)
    {
        var candidates = MigrationFiles().Where(f => f.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal)).ToList();
        var contents = git.ReadFiles(commit, candidates);
        return candidates
            .Where(f => contents.TryGetValue(f, out var text) && DesignerFileParser.ParseSnapshotContexts(text).Contains(contextName))
            .ToList();
    }

    private IEnumerable<string> MigrationFiles() =>
        git.ListFiles(commit, migrationsDirectory)
            .Where(f => !f.Split('/').Any(segment => segment is "bin" or "obj"))
            .Order(StringComparer.Ordinal);
}
