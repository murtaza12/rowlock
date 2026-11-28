using System.Text.Json;
using System.Text.Json.Serialization;
using RowLock.Core;

namespace RowLock.Cli.Config;

/// <summary>rowlock.json: safe to commit, holds no secrets.</summary>
public sealed class ConfigFile
{
    public const string FileName = "rowlock.json";

    public required string Path { get; init; }

    public string Directory => System.IO.Path.GetDirectoryName(Path)!;

    public string? Project { get; init; }

    public string? Context { get; init; }

    public string? MigrationsFolder { get; init; }

    /// <summary>In file order.</summary>
    public IReadOnlyList<(string Name, EnvironmentEntry Entry)> Environments { get; init; } = [];

    public sealed class EnvironmentEntry
    {
        public string? Provider { get; set; }

        public string? ConnectionStringEnv { get; set; }

        public string? Label { get; set; }

        public string? HistorySchema { get; set; }

        public string? HistoryTable { get; set; }
    }

    private sealed class Root
    {
        public string? Project { get; set; }

        public string? Context { get; set; }

        public string? MigrationsFolder { get; set; }

        public JsonElement? Environments { get; set; }

        [JsonPropertyName("$schema")]
        public string? Schema { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Finds rowlock.json in <paramref name="startDirectory"/> or a parent, stopping at the git repository root.</summary>
    public static string? Find(string startDirectory)
    {
        for (var dir = new DirectoryInfo(startDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, ".git")) || File.Exists(System.IO.Path.Combine(dir.FullName, ".git")))
            {
                return null;
            }
        }

        return null;
    }

    public static ConfigFile Load(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new RowLockUsageException($"Config file not found: {path}.");
        }

        var shown = System.IO.Path.GetFileName(fullPath);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(fullPath), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            RejectSecrets(doc.RootElement, shown);

            var root = doc.RootElement.Deserialize<Root>(JsonOptions)
                ?? throw new RowLockUsageException($"{shown} is empty. Remove it or add settings.");

            var environments = new List<(string, EnvironmentEntry)>();
            if (root.Environments is { ValueKind: JsonValueKind.Object } envs)
            {
                foreach (var prop in envs.EnumerateObject())
                {
                    var entry = prop.Value.Deserialize<EnvironmentEntry>(JsonOptions)
                        ?? throw new RowLockUsageException($"{shown}: environment '{prop.Name}' is empty.");
                    environments.Add((prop.Name, entry));
                }
            }
            else if (root.Environments is { ValueKind: not JsonValueKind.Null })
            {
                throw new RowLockUsageException($"{shown}: \"environments\" must be an object, like {{ \"dev\": {{ \"provider\": \"sqlserver\", \"connectionStringEnv\": \"ROWLOCK_DEV\" }} }}.");
            }

            return new ConfigFile
            {
                Path = fullPath,
                Project = root.Project,
                Context = root.Context,
                MigrationsFolder = root.MigrationsFolder,
                Environments = environments,
            };
        }
        catch (JsonException ex)
        {
            var at = ex.Path is null ? string.Empty : $" at {ex.Path}";
            var line = ex.LineNumber is null ? string.Empty : $" (line {ex.LineNumber + 1})";
            var detail = ex.Message.Contains("could not be mapped", StringComparison.Ordinal)
                ? "it contains a setting RowLock doesn't know. Check the spelling against the README."
                : "it is not valid JSON.";
            throw new RowLockUsageException($"Could not read {shown}{at}{line}: {detail}");
        }
    }

    /// <summary>A connection string in a committed file is exactly what RowLock exists to prevent.</summary>
    private static void RejectSecrets(JsonElement element, string shown)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                var key = prop.Name.ToLowerInvariant();
                if (key is "connectionstring" or "connection" or "password" or "pwd")
                {
                    throw new RowLockUsageException(
                        $"{shown} contains \"{prop.Name}\". Never put connection strings or passwords in rowlock.json. " +
                        "Set \"connectionStringEnv\" to the NAME of an environment variable that holds the connection string, and remove the secret from the file and from git history.");
                }

                RejectSecrets(prop.Value, shown);
            }
        }
    }
}
