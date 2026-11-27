namespace RowLock.Core.Status;

/// <summary>
/// Compares migrations in code with what each environment has applied.
/// Pure and deterministic: same input, same report, byte for byte.
/// </summary>
public static class MigrationComparer
{
    public static StatusReport Compare(IEnumerable<string> codeMigrationIds, IReadOnlyList<EnvironmentHistory> environments)
    {
        ArgumentNullException.ThrowIfNull(codeMigrationIds);
        ArgumentNullException.ThrowIfNull(environments);
        EnsureUniqueNames(environments);

        var code = codeMigrationIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var comparisons = environments.Select(e => CompareOne(code, e)).ToList();

        return new StatusReport(
            CodeMigrations: code,
            Environments: comparisons,
            Rows: BuildRows(code, environments, comparisons),
            Findings: BuildFindings(comparisons),
            Summary: BuildSummary(comparisons));
    }

    private static EnvironmentComparison CompareOne(IReadOnlyList<string> code, EnvironmentHistory env)
    {
        var applied = env.AppliedIds;
        var codeSet = new HashSet<string>(code, StringComparer.Ordinal);

        // code is sorted ordinally, so the last match is the highest ID present in both.
        var latest = code.LastOrDefault(applied.Contains);

        var inBoth = code.Where(applied.Contains).ToList();
        var missing = code.Where(id => !applied.Contains(id)).ToList();
        var gaps = latest is null ? new List<string>() : missing.Where(id => string.CompareOrdinal(id, latest) < 0).ToList();
        var pending = latest is null ? missing : missing.Where(id => string.CompareOrdinal(id, latest) > 0).ToList();
        var notInCode = applied.Where(id => !codeSet.Contains(id)).Order(StringComparer.Ordinal).ToList();

        return new EnvironmentComparison(env.Name, env.State, env.UnreachableReason, latest, inBoth, gaps, pending, notInCode);
    }

    private static List<MigrationRow> BuildRows(
        IReadOnlyList<string> code,
        IReadOnlyList<EnvironmentHistory> environments,
        IReadOnlyList<EnvironmentComparison> comparisons)
    {
        var codeSet = new HashSet<string>(code, StringComparer.Ordinal);
        var allIds = code
            .Concat(environments.SelectMany(e => e.AppliedIds))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        var lookups = comparisons.Select(c => (
            Comparison: c,
            Applied: c.Applied.ToHashSet(StringComparer.Ordinal),
            Gaps: c.Gaps.ToHashSet(StringComparer.Ordinal),
            Pending: c.Pending.ToHashSet(StringComparer.Ordinal),
            NotInCode: c.NotInCode.ToHashSet(StringComparer.Ordinal))).ToList();

        return allIds.Select(id =>
        {
            var states = new Dictionary<string, MigrationState>(StringComparer.Ordinal);
            foreach (var l in lookups)
            {
                states[l.Comparison.Name] =
                    !l.Comparison.IsReachable ? MigrationState.Unknown
                    : l.Applied.Contains(id) ? MigrationState.Applied
                    : l.Gaps.Contains(id) ? MigrationState.Gap
                    : l.Pending.Contains(id) ? MigrationState.Pending
                    : l.NotInCode.Contains(id) ? MigrationState.NotInCode
                    : MigrationState.Absent;
            }

            return new MigrationRow(id, codeSet.Contains(id), states);
        }).ToList();
    }

    // Order: not in code → gap → behind → in sync (website order), then unreachable.
    // Within each group, environments keep their configured order and IDs are ordinal.
    private static List<Finding> BuildFindings(IReadOnlyList<EnvironmentComparison> comparisons)
    {
        var reachable = comparisons.Where(c => c.IsReachable).ToList();
        var findings = new List<Finding>();

        foreach (var c in reachable)
        {
            findings.AddRange(c.NotInCode.Select(id => new Finding(
                FindingKind.NotInCode, c.Name, FindingText.NotInCodeTitle(c.Name, id), FindingText.NotInCodeBody(c.Name, id), [id])));
        }

        foreach (var c in reachable)
        {
            findings.AddRange(c.Gaps.Select(id => new Finding(
                FindingKind.Gap, c.Name, FindingText.GapTitle(c.Name, id), FindingText.GapBody(c.Name, id), [id])));
        }

        foreach (var c in reachable.Where(c => c.Pending.Count > 0))
        {
            findings.Add(new Finding(
                FindingKind.Behind, c.Name, FindingText.BehindTitle(c.Name, c.Pending.Count), FindingText.BehindBody(c.Pending), c.Pending));
        }

        foreach (var c in reachable.Where(c => c.InSync))
        {
            findings.Add(new Finding(FindingKind.InSync, c.Name, FindingText.InSyncTitle(c.Name), string.Empty, []));
        }

        foreach (var c in comparisons.Where(c => !c.IsReachable))
        {
            findings.Add(new Finding(
                FindingKind.Unreachable, c.Name, FindingText.UnreachableTitle(c.Name), FindingText.UnreachableBody(c.UnreachableReason ?? "Unknown error."), []));
        }

        return findings;
    }

    private static string BuildSummary(IReadOnlyList<EnvironmentComparison> comparisons)
    {
        var reachable = comparisons.Where(c => c.IsReachable).ToList();
        return FindingText.Summary(reachable.Count(c => !c.InSync), reachable.Count);
    }

    private static void EnsureUniqueNames(IReadOnlyList<EnvironmentHistory> environments)
    {
        var duplicate = environments
            .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);

        if (duplicate is not null)
        {
            throw new ArgumentException($"Environment '{duplicate.Key}' is listed more than once. Give each environment a unique name.");
        }
    }
}
