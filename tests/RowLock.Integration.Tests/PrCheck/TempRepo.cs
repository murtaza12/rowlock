using System.Diagnostics;

namespace RowLock.Integration.Tests.PrCheck;

/// <summary>A throwaway git repository with an EF Core-shaped project, for pr-check tests.</summary>
internal sealed class TempRepo : IDisposable
{
    public const string Migrations = "src/Orders.Api/Migrations";

    public TempRepo()
    {
        Root = Directory.CreateTempSubdirectory("rowlock-git-").FullName;
        Git("init", "-q", "-b", "main");
    }

    public string Root { get; }

    public void Dispose()
    {
        // git marks object files read-only on Windows.
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(f, FileAttributes.Normal);
        }

        Directory.Delete(Root, recursive: true);
    }

    public string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" }.Concat(args))
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr.Result}");
        }

        return stdout.Result;
    }

    public void Write(string path, string content)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public void Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "--allow-empty", "-m", message);
    }

    public void Checkout(string branch, bool create = false)
    {
        if (create)
        {
            Git("checkout", "-q", "-b", branch);
        }
        else
        {
            Git("checkout", "-q", branch);
        }
    }

    /// <summary>
    /// Adds a migration the way <c>dotnet ef migrations add</c> does: migration file, Designer file,
    /// and a change to the context's model snapshot.
    /// </summary>
    public void AddMigration(string id, string context = "AppDbContext", string folder = Migrations, string up = "")
    {
        var cls = id[(id.IndexOf('_') + 1)..];
        Write($"{folder}/{id}.cs", $"partial class {cls} : Migration\n{{\n    protected override void Up(MigrationBuilder migrationBuilder)\n    {{\n{up}\n    }}\n}}\n");
        Write($"{folder}/{id}.Designer.cs", $$"""
            [DbContext(typeof({{context}}))]
            [Migration("{{id}}")]
            partial class {{cls}} { }

            """);

        var snapshot = $"{folder}/{context}ModelSnapshot.cs";
        var full = Path.Combine(Root, snapshot);
        var existing = File.Exists(full) ? File.ReadAllText(full) : $"[DbContext(typeof({context}))]\npartial class {context}ModelSnapshot : ModelSnapshot\n{{\n}}\n";
        Write(snapshot, existing.Replace("}\n", $"    // model after {id}\n}}\n", StringComparison.Ordinal));
    }
}
