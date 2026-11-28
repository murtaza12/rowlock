using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using RowLock.Core;
using RowLock.Core.Git;

namespace RowLock.Data.Git;

/// <summary>Runs the <c>git</c> executable. Only read commands; never changes the repository.</summary>
public sealed class GitProcessClient : IGitClient
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private GitProcessClient(string root) => RepositoryRoot = root;

    public string RepositoryRoot { get; }

    /// <summary>Opens the repository that contains <paramref name="directory"/>.</summary>
    public static GitProcessClient Open(string directory)
    {
        var result = Run(directory, ["rev-parse", "--show-toplevel"]);
        if (result.ExitCode != 0)
        {
            throw new RowLockUsageException(
                $"{directory} is not inside a git repository. Run rowlock pr-check from your repository (in CI, check it out with actions/checkout).");
        }

        return new GitProcessClient(Path.GetFullPath(result.StdoutText.Trim()));
    }

    public string ResolveCommit(string revision)
    {
        var result = Git(["rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{commit}"]);
        if (result.ExitCode != 0)
        {
            var hint = IsShallow()
                ? " This is a shallow clone: in GitHub Actions use actions/checkout with fetch-depth: 0."
                : $" Fetch it first (for example: git fetch origin {StripRemote(revision)}).";
            throw new RowLockUsageException($"Git can't find '{revision}'.{hint}");
        }

        return result.StdoutText.Trim();
    }

    public IReadOnlyList<string> Parents(string commit) =>
        GitOrThrow(["rev-list", "--parents", "-n", "1", commit]).StdoutText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1).ToList();

    public string? MergeBase(string a, string b)
    {
        var result = Git(["merge-base", a, b]);
        return result.ExitCode == 0 ? result.StdoutText.Trim() : null;
    }

    public IReadOnlyList<string> ListFiles(string commit, string directory) =>
        SplitNul(GitOrThrow(["ls-tree", "-r", "--name-only", "-z", commit, "--", Spec(directory)]).StdoutText);

    public IReadOnlyList<string> ChangedFiles(string from, string to, string directory) =>
        SplitNul(GitOrThrow(["diff", "--name-only", "--no-renames", "-z", from, to, "--", Spec(directory)]).StdoutText);

    public string? SubjectOfCommitAdding(string from, string to, string path)
    {
        // --first-parent -m: report the commit on the base branch itself (squash or merge commit), which carries the PR number.
        var result = GitOrThrow(["log", "--first-parent", "-m", "--diff-filter=A", "--format=%s", $"{from}..{to}", "--", path]);
        var lines = result.StdoutText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? null : lines[^1].Trim();
    }

    public IReadOnlyDictionary<string, string> ReadFiles(string commit, IReadOnlyCollection<string> paths)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths.Count == 0)
        {
            return files;
        }

        // One process for all files: "git cat-file --batch" reads "<commit>:<path>" lines.
        var input = string.Concat(paths.Select(p => $"{commit}:{p}\n"));
        var result = Run(RepositoryRoot, ["cat-file", "--batch"], input);
        if (result.ExitCode != 0)
        {
            throw Failure("cat-file", result);
        }

        var data = result.Stdout;
        var pos = 0;
        foreach (var path in paths)
        {
            var eol = Array.IndexOf(data, (byte)'\n', pos);
            var header = Encoding.ASCII.GetString(data, pos, eol - pos);
            pos = eol + 1;
            if (header.EndsWith(" missing", StringComparison.Ordinal))
            {
                continue;
            }

            var size = int.Parse(header[(header.LastIndexOf(' ') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            var content = Utf8.GetString(data, pos, size);
            files[path] = content.Length > 0 && content[0] == '﻿' ? content[1..] : content;
            pos += size + 1;
        }

        return files;
    }

    private bool IsShallow() => Git(["rev-parse", "--is-shallow-repository"]).StdoutText.Trim() == "true";

    private GitResult Git(IReadOnlyList<string> args) => Run(RepositoryRoot, args);

    private GitResult GitOrThrow(IReadOnlyList<string> args)
    {
        var result = Git(args);
        return result.ExitCode == 0 ? result : throw Failure(args[0], result);
    }

    private static RowLockUsageException Failure(string command, GitResult result) =>
        new($"git {command} failed: {result.Stderr.Trim()}");

    private static string Spec(string directory) => directory is "" or "." ? "." : directory.TrimEnd('/') + "/";

    private static string StripRemote(string revision) => revision.StartsWith("origin/", StringComparison.Ordinal) ? revision[7..] : revision;

    private static List<string> SplitNul(string text) => text.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();

    private sealed record GitResult(int ExitCode, byte[] Stdout, string Stderr)
    {
        public string StdoutText => Utf8.GetString(Stdout);
    }

    private static GitResult Run(string workingDirectory, IReadOnlyList<string> args, string? stdin = null)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Utf8,
        };
        foreach (var a in new[] { "-c", "core.quotepath=off", "--no-pager" }.Concat(args))
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["LC_ALL"] = "C";

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new RowLockUsageException("Could not start git.");
        }
        catch (Win32Exception)
        {
            throw new RowLockUsageException("git was not found. Install git and make sure it is on PATH.");
        }

        using (process)
        {
            var stdout = new MemoryStream();
            var copyOut = process.StandardOutput.BaseStream.CopyToAsync(stdout);
            var readErr = process.StandardError.ReadToEndAsync();

            if (stdin is not null)
            {
                // Written while stdout drains, so large batches can't deadlock.
                var bytes = Utf8.GetBytes(stdin);
                process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                process.StandardInput.Close();
            }

            Task.WaitAll(copyOut, readErr);
            process.WaitForExit();
            return new GitResult(process.ExitCode, stdout.ToArray(), readErr.Result);
        }
    }
}
