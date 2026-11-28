namespace RowLock.Core.Git;

/// <summary>
/// Read-only access to a git repository. Paths are relative to the repository root, with forward slashes.
/// Every method throws <see cref="RowLockUsageException"/> with a next step when git fails.
/// </summary>
public interface IGitClient
{
    /// <summary>Absolute path of the repository's top-level folder.</summary>
    string RepositoryRoot { get; }

    /// <summary>Full commit hash for a branch, tag or hash.</summary>
    string ResolveCommit(string revision);

    /// <summary>Parent commits of <paramref name="commit"/>, first parent first.</summary>
    IReadOnlyList<string> Parents(string commit);

    /// <summary>Best common ancestor, or null when the histories share none (e.g. a shallow clone).</summary>
    string? MergeBase(string a, string b);

    /// <summary>All files under <paramref name="directory"/> at <paramref name="commit"/>, recursively.</summary>
    IReadOnlyList<string> ListFiles(string commit, string directory);

    /// <summary>Contents of the given files at <paramref name="commit"/>. Missing files are left out.</summary>
    IReadOnlyDictionary<string, string> ReadFiles(string commit, IReadOnlyCollection<string> paths);

    /// <summary>Files under <paramref name="directory"/> that differ between two commits.</summary>
    IReadOnlyList<string> ChangedFiles(string from, string to, string directory);

    /// <summary>
    /// Subject of the commit on <paramref name="to"/>'s first-parent line (after <paramref name="from"/>)
    /// that added <paramref name="path"/>: the squash or merge commit of the PR that brought it in. Null if not found.
    /// </summary>
    string? SubjectOfCommitAdding(string from, string to, string path);
}
