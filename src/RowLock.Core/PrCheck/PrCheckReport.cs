using RowLock.Core.LockRules;
using RowLock.Core.Migrations;

namespace RowLock.Core.PrCheck;

/// <summary>Kinds of pr-check findings, in the order they are reported.</summary>
public enum PrCheckKind
{
    OutdatedMigration,
    SnapshotChangedOnBothSides,
    MigrationOrder,
    LockRisk,
}

/// <param name="MigrationId">The branch's migration the finding is about; null for file-level findings.</param>
/// <param name="File">Repo-relative path of the file to look at.</param>
/// <param name="RelatedMigrationIds">Base-branch migrations involved, for machine-readable output.</param>
/// <param name="Risk">Set for <see cref="PrCheckKind.LockRisk"/> only.</param>
/// <param name="Line">1-based line in <paramref name="File"/>, when known.</param>
public sealed record PrFinding(
    PrCheckKind Kind,
    string? MigrationId,
    string File,
    string Title,
    string Body,
    string Fix,
    IReadOnlyList<string> RelatedMigrationIds,
    LockRisk? Risk = null,
    int? Line = null);

public sealed record PrCheckReport(
    string BaseRef,
    string BaseCommit,
    string HeadCommit,
    string MergeBase,
    string ContextName,
    IReadOnlyList<CodeMigration> AddedMigrations,
    IReadOnlyList<PrFinding> Findings,
    IReadOnlyList<DiscoveryWarning> Warnings)
{
    public string Summary => PrCheckText.Summary(Findings.Count, AddedMigrations.Count, BaseRef);
}
