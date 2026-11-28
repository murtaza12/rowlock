using System.Text.RegularExpressions;
using RowLock.Core.Git;
using RowLock.Core.Migrations;

namespace RowLock.Core.PrCheck;

/// <param name="MigrationsDirectory">Repo-relative, forward slashes (e.g. <c>src/Orders.Api/Migrations</c>).</param>
/// <param name="LockRulesProvider">When set, also analyse the Up() of added migrations for lock risks on this provider.</param>
/// <param name="HeadRef">The branch tip to check. Null means HEAD (see <see cref="PrChecker.Run"/> for merge-commit handling).</param>
public sealed record PrCheckRequest(
    string BaseRef,
    string MigrationsDirectory,
    string? Context,
    History.DatabaseProvider? LockRulesProvider = null,
    string? HeadRef = null);

/// <summary>
/// Compares HEAD with merge-base(base, HEAD) and with base. Sets used below (IDs of the selected context):
/// H = at HEAD, M = at the merge-base, B = at base. "Added on this branch" = H − M − B.
/// </summary>
public static partial class PrChecker
{
    public static PrCheckReport Run(IGitClient git, PrCheckRequest request)
    {
        var baseCommit = git.ResolveCommit(request.BaseRef);
        var head = git.ResolveCommit(request.HeadRef ?? "HEAD");
        var notes = new List<string>();

        // CI systems often check out a test merge of the branch into base (GitHub: refs/pull/N/merge).
        // That commit already contains base's migrations, which would hide exactly the conflicts we look for,
        // so check the branch tip (its second parent) instead.
        if (request.HeadRef is null && git.Parents(head) is [var first, var branchTip] && first == baseCommit)
        {
            notes.Add(PrCheckText.MergeCommitNote(request.BaseRef, branchTip));
            head = branchTip;
        }
        var mergeBase = git.MergeBase(baseCommit, head)
            ?? throw new RowLockUsageException(
                $"HEAD and {request.BaseRef} have no common history. In GitHub Actions, check out with fetch-depth: 0 so the full history is available.");

        var headSource = new GitMigrationSource(git, head, request.MigrationsDirectory);
        var baseSource = new GitMigrationSource(git, baseCommit, request.MigrationsDirectory);
        var mergeBaseSource = new GitMigrationSource(git, mergeBase, request.MigrationsDirectory);

        var selection = ContextSelector.Select(headSource.Discover(), request.Context);
        var context = selection.ContextName;

        HashSet<string> Ids(IMigrationSource s) => s.Discover().Migrations
            .Where(m => m.ContextName == context).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);

        var h = selection.Migrations.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var b = Ids(baseSource);
        var m = Ids(mergeBaseSource);

        var added = selection.Migrations
            .Where(x => !m.Contains(x.Id) && !b.Contains(x.Id))
            .GroupBy(x => x.Id, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(x => x.Id, StringComparer.Ordinal)
            .ToList();

        // Base migrations that arrived after the branch point and that this branch doesn't have.
        var newOnBase = b.Where(id => !m.Contains(id) && !h.Contains(id)).Order(StringComparer.Ordinal).ToList();
        var baseFiles = baseSource.Discover().Migrations.Where(x => x.ContextName == context)
            .GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().FilePath, StringComparer.Ordinal);
        var headSnapshots = headSource.SnapshotFiles(context);

        var findings = new List<PrFinding>();
        var flaggedOutdated = new HashSet<string>(StringComparer.Ordinal);

        // 1. Outdated migration: base has a newer migration this branch doesn't contain.
        foreach (var a in added)
        {
            var newer = newOnBase.Where(id => string.CompareOrdinal(id, a.Id) > 0).ToList();
            if (newer.Count == 0)
            {
                continue;
            }

            var described = newer.Select(id => id + PrCheckText.PrSuffix(PrNumber(git.SubjectOfCommitAdding(mergeBase, baseCommit, baseFiles[id])))).ToList();
            var file = MigrationFile(a.FilePath);
            findings.Add(new PrFinding(
                PrCheckKind.OutdatedMigration, a.Id, file,
                PrCheckText.OutdatedTitle(a.Id, newer, request.BaseRef),
                PrCheckText.OutdatedBody(request.BaseRef, described),
                PrCheckText.RegenerateFix(request.BaseRef, Name(a.Id), file, headSnapshots),
                newer));
            flaggedOutdated.Add(a.Id);
        }

        // 2. Snapshot touched on both sides since the merge-base, even if git would merge it cleanly.
        var changedOnBranch = git.ChangedFiles(mergeBase, head, request.MigrationsDirectory).ToHashSet(StringComparer.Ordinal);
        var changedOnBase = git.ChangedFiles(mergeBase, baseCommit, request.MigrationsDirectory).ToHashSet(StringComparer.Ordinal);
        var snapshots = headSnapshots.Union(baseSource.SnapshotFiles(context), StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (var snapshot in snapshots.Where(s => changedOnBranch.Contains(s) && changedOnBase.Contains(s)))
        {
            findings.Add(new PrFinding(
                PrCheckKind.SnapshotChangedOnBothSides, null, snapshot,
                PrCheckText.SnapshotTitle(snapshot, request.BaseRef),
                PrCheckText.SnapshotBody(request.BaseRef),
                PrCheckText.SnapshotFix(request.BaseRef, snapshot),
                []));
        }

        // 3. Ordering: a branch migration older than the newest migration on base. Skipped where check 1
        //    already fired: regenerating that migration fixes the order too.
        var latestOnBase = b.Order(StringComparer.Ordinal).LastOrDefault();
        if (latestOnBase is not null)
        {
            foreach (var a in added.Where(a => !flaggedOutdated.Contains(a.Id) && string.CompareOrdinal(a.Id, latestOnBase) < 0))
            {
                var file = MigrationFile(a.FilePath);
                findings.Add(new PrFinding(
                    PrCheckKind.MigrationOrder, a.Id, file,
                    PrCheckText.OrderTitle(a.Id, latestOnBase),
                    PrCheckText.OrderBody(a.Id, latestOnBase, request.BaseRef),
                    PrCheckText.RegenerateFix(request.BaseRef, Name(a.Id), file, headSnapshots),
                    [latestOnBase]));
            }
        }

        // 4. Lock risk: only Up() of the migrations this branch adds.
        var warnings = selection.Warnings.ToList();
        if (request.LockRulesProvider is { } provider && added.Count > 0)
        {
            var files = added.Select(a => MigrationFile(a.FilePath)).ToList();
            var sources = git.ReadFiles(head, files);
            foreach (var a in added)
            {
                var file = MigrationFile(a.FilePath);
                if (!sources.TryGetValue(file, out var source))
                {
                    warnings.Add(new DiscoveryWarning(file, $"Expected the migration code for {a.Id} here; lock rules were skipped for it."));
                    continue;
                }

                findings.AddRange(LockRules.LockRuleAnalyzer.Analyze(source, provider).Select(l => new PrFinding(
                    PrCheckKind.LockRisk, a.Id, file,
                    $"{PrCheckText.RiskLabel(l.Risk)}: {l.Title}",
                    l.Body, l.Fix, [], l.Risk, l.Line)));
            }
        }

        var ordered = findings
            .OrderBy(f => f.Kind)
            .ThenBy(f => f.Risk ?? 0)
            .ThenBy(f => f.MigrationId ?? f.File, StringComparer.Ordinal)
            .ThenBy(f => f.Line ?? 0)
            .ToList();
        return new PrCheckReport(request.BaseRef, baseCommit, head, mergeBase, context, added, ordered, warnings) { Notes = notes };
    }

    /// <summary>"(#123)" at the end of a squash-merge subject, or GitHub's "Merge pull request #123 from …".</summary>
    public static int? PrNumber(string? subject)
    {
        if (subject is null)
        {
            return null;
        }

        var match = SquashPr().Match(subject);
        if (!match.Success)
        {
            match = MergePr().Match(subject);
        }

        return match.Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    private static string MigrationFile(string designerPath) =>
        designerPath.EndsWith(".Designer.cs", StringComparison.Ordinal) ? designerPath[..^".Designer.cs".Length] + ".cs" : designerPath;

    private static string Name(string id) => id.IndexOf('_') is var i and >= 0 ? id[(i + 1)..] : id;

    [GeneratedRegex(@"\(#(\d+)\)\s*$")]
    private static partial Regex SquashPr();

    [GeneratedRegex(@"^Merge pull request #(\d+)\b")]
    private static partial Regex MergePr();
}
