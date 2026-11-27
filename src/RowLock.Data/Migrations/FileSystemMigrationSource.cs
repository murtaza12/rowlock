using RowLock.Core;
using RowLock.Core.Migrations;

namespace RowLock.Data.Migrations;

/// <summary>Finds migrations by parsing <c>*.Designer.cs</c> files under the project's migrations folder.</summary>
public sealed class FileSystemMigrationSource(string projectPath, string migrationsFolder = "Migrations") : IMigrationSource
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj" };

    public MigrationDiscovery Discover()
    {
        var projectDir = ResolveProjectDirectory(projectPath);
        var migrationsDir = Path.GetFullPath(Path.Combine(projectDir, migrationsFolder));
        var shownLocation = Relative(Directory.GetCurrentDirectory(), migrationsDir);

        if (!Directory.Exists(migrationsDir))
        {
            throw new RowLockUsageException(
                $"Migrations folder not found: {shownLocation}. " +
                "If your migrations live somewhere else, set --migrations-folder (relative to the project) or \"migrationsFolder\" in rowlock.json.");
        }

        var migrations = new List<CodeMigration>();
        var warnings = new List<DiscoveryWarning>();

        foreach (var file in EnumerateDesignerFiles(migrationsDir).Order(StringComparer.Ordinal))
        {
            var (found, problems) = DesignerFileParser.Parse(File.ReadAllText(file), Relative(projectDir, file));
            migrations.AddRange(found);
            warnings.AddRange(problems);
        }

        return new MigrationDiscovery(migrations, warnings, shownLocation);
    }

    private static string ResolveProjectDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full) && full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetDirectoryName(full)!;
        }

        if (Directory.Exists(full))
        {
            return full;
        }

        throw new RowLockUsageException(
            $"Project not found: {path}. Pass --project with the folder or .csproj that contains your migrations, or set \"project\" in rowlock.json.");
    }

    private static IEnumerable<string> EnumerateDesignerFiles(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*.Designer.cs"))
        {
            yield return file;
        }

        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(sub)))
            {
                continue;
            }

            foreach (var file in EnumerateDesignerFiles(sub))
            {
                yield return file;
            }
        }
    }

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');
}
