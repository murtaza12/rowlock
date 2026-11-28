using RowLock.Core.Migrations;

namespace RowLock.Core.PrCheck;

/// <summary>Kinds of pr-check findings, in the order they are reported.</summary>
public enum PrCheckKind
{
    OutdatedMigration,
    SnapshotChangedOnBothSides,
    MigrationOrder,
}

/// <param name="MigrationId">The branch's migration the finding is about; null for file-level findings.</param>
/// <param name="File">Repo-relative path of the file to look at.</param>
/// <param name="RelatedMigrationIds">Base-branch migrations involved, for machine-readable output.</param>
public sealed record PrFinding(
    PrCheckKind Kind,
    string? MigrationId,
    string File,
    string Title,
    string Body,
    string Fix,
    IReadOnlyList<string> RelatedMigrationIds);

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
