using RowLock.Core;
using RowLock.Core.PrCheck;
using RowLock.Data.Git;

namespace RowLock.Integration.Tests.PrCheck;

public sealed class PrCheckerTests : IDisposable
{
    private const string Initial = "20261002101500_InitialCreate";
    private const string Customers = "20261018143000_AddCustomers";
    private const string Snapshot = $"{TempRepo.Migrations}/AppDbContextModelSnapshot.cs";

    private readonly TempRepo _repo = new();

    public PrCheckerTests()
    {
        _repo.AddMigration(Initial);
        _repo.Commit("Initial");
        _repo.AddMigration(Customers);
        _repo.Commit("Add customers (#1)");
    }

    public void Dispose() => _repo.Dispose();

    private PrCheckReport Check(string baseRef = "main", string? context = null) =>
        PrChecker.Run(GitProcessClient.Open(_repo.Root), new PrCheckRequest(baseRef, TempRepo.Migrations, context));

    [Fact]
    public void Branch_adding_the_newest_migration_with_main_unchanged_is_clean()
    {
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");

        var report = Check();

        Assert.Empty(report.Findings);
        Assert.Equal(["20261120110000_AddInvoices"], report.AddedMigrations.Select(m => m.Id));
        Assert.Equal("No migration conflicts found", report.Summary);
    }

    [Fact]
    public void Branch_without_migrations_is_clean()
    {
        _repo.Checkout("feature", create: true);
        _repo.Write("src/Orders.Api/Program.cs", "// app change");
        _repo.Commit("App change");

        var report = Check();

        Assert.Empty(report.Findings);
        Assert.Empty(report.AddedMigrations);
    }

    [Fact]
    public void Outdated_when_main_got_a_newer_migration_after_branching_squash_pr_number()
    {
        // The founder's incident: two developers add migrations on their own branches at the same time.
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");

        _repo.Checkout("main");
        _repo.AddMigration("20261122090000_AddOrderStatus");
        _repo.Commit("Add order status (#42)");
        _repo.Checkout("feature");

        var report = Check();

        var outdated = Assert.Single(report.Findings, f => f.Kind == PrCheckKind.OutdatedMigration);
        Assert.Equal("20261120110000_AddInvoices", outdated.MigrationId);
        Assert.Equal($"{TempRepo.Migrations}/20261120110000_AddInvoices.cs", outdated.File);
        Assert.Equal("20261120110000_AddInvoices was created without 20261122090000_AddOrderStatus from main", outdated.Title);
        Assert.Contains("main has 20261122090000_AddOrderStatus (#42), which this branch doesn't have", outdated.Body);
        Assert.Contains($"git checkout main -- {Snapshot}", outdated.Fix);
        Assert.Contains("dotnet ef migrations add AddInvoices", outdated.Fix);

        // Both sides changed the snapshot too; ordering is not repeated for the same migration.
        Assert.Contains(report.Findings, f => f.Kind == PrCheckKind.SnapshotChangedOnBothSides && f.File == Snapshot);
        Assert.DoesNotContain(report.Findings, f => f.Kind == PrCheckKind.MigrationOrder);
        Assert.Equal("RowLock found 2 migration issues against main", report.Summary);
    }

    [Fact]
    public void Pr_number_from_a_github_merge_commit()
    {
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");

        _repo.Checkout("main");
        _repo.Checkout("team/status", create: true);
        _repo.AddMigration("20261122090000_AddOrderStatus");
        _repo.Commit("Add order status");
        _repo.Checkout("main");
        _repo.Git("merge", "--no-ff", "-q", "team/status", "-m", "Merge pull request #57 from team/status");
        _repo.Checkout("feature");

        var outdated = Assert.Single(Check().Findings, f => f.Kind == PrCheckKind.OutdatedMigration);
        Assert.Contains("20261122090000_AddOrderStatus (#57)", outdated.Body);
    }

    [Fact]
    public void No_pr_number_when_the_subject_has_none()
    {
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");
        _repo.Checkout("main");
        _repo.AddMigration("20261122090000_AddOrderStatus");
        _repo.Commit("Add order status");
        _repo.Checkout("feature");

        var outdated = Assert.Single(Check().Findings, f => f.Kind == PrCheckKind.OutdatedMigration);
        Assert.Contains("main has 20261122090000_AddOrderStatus, which", outdated.Body);
    }

    [Fact]
    public void Snapshot_on_both_sides_without_newer_base_migration()
    {
        // main's new migration is OLDER than the branch's: no outdated/order finding, but the snapshot merge is still risky.
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");
        _repo.Checkout("main");
        _repo.AddMigration("20261119080000_AddProducts");
        _repo.Commit("Add products (#7)");
        _repo.Checkout("feature");

        var finding = Assert.Single(Check().Findings);
        Assert.Equal(PrCheckKind.SnapshotChangedOnBothSides, finding.Kind);
        Assert.Equal(Snapshot, finding.File);
        Assert.Equal("AppDbContextModelSnapshot.cs changed on this branch and on main", finding.Title);
    }

    [Fact]
    public void Order_warning_when_branch_migration_sorts_before_the_latest_on_main()
    {
        // Branch is up to date with main (contains its latest), but carries a migration with an older ID,
        // e.g. created long ago and rebased without regenerating.
        _repo.AddMigration("20261125170000_AddShipping");
        _repo.Commit("Add shipping (#9)");
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");

        var finding = Assert.Single(Check().Findings);
        Assert.Equal(PrCheckKind.MigrationOrder, finding.Kind);
        Assert.Equal("20261120110000_AddInvoices sorts before 20261125170000_AddShipping", finding.Title);
        Assert.Equal(["20261125170000_AddShipping"], finding.RelatedMigrationIds);
    }

    [Fact]
    public void Running_on_main_itself_is_clean()
    {
        Assert.Empty(Check().Findings);
        Assert.Empty(Check().AddedMigrations);
    }

    [Fact]
    public void Branch_that_merged_main_in_is_compared_from_the_new_merge_base()
    {
        _repo.Checkout("feature", create: true);
        _repo.Write("src/Orders.Api/Program.cs", "// wip");
        _repo.Commit("wip");
        _repo.Checkout("main");
        _repo.AddMigration("20261122090000_AddOrderStatus");
        _repo.Commit("Add order status (#42)");
        _repo.Checkout("feature");
        _repo.Git("merge", "-q", "main", "-m", "Merge main");
        _repo.AddMigration("20261128100000_AddInvoices");
        _repo.Commit("Add invoices");

        var report = Check();

        Assert.Empty(report.Findings);
        Assert.Equal(["20261128100000_AddInvoices"], report.AddedMigrations.Select(m => m.Id));
    }

    [Fact]
    public void Other_contexts_are_ignored_when_a_context_is_chosen()
    {
        _repo.AddMigration("20261010000000_AuditInit", context: "AuditContext");
        _repo.Commit("Audit");
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");
        _repo.Checkout("main");
        _repo.AddMigration("20261122090000_AuditMore", context: "AuditContext");
        _repo.Commit("Audit more (#3)");
        _repo.Checkout("feature");

        Assert.Empty(Check(context: "AppDbContext").Findings);
        var audit = Check(context: "AuditContext");
        Assert.Empty(audit.Findings); // branch added no AuditContext migrations and didn't touch its snapshot
    }

    [Fact]
    public void Multiple_contexts_without_choice_fail_with_list()
    {
        _repo.AddMigration("20261010000000_AuditInit", context: "AuditContext");
        _repo.Commit("Audit");

        var ex = Assert.Throws<RowLockUsageException>(() => Check());
        Assert.Contains("AppDbContext, AuditContext", ex.Message);
    }

    [Fact]
    public void Unknown_base_fails_with_fetch_hint()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => Check("origin/main"));

        Assert.Contains("Git can't find 'origin/main'", ex.Message);
        Assert.Contains("git fetch origin main", ex.Message);
    }

    [Fact]
    public void Not_a_repository_fails_with_next_step()
    {
        var dir = Directory.CreateTempSubdirectory("rowlock-nogit-").FullName;
        try
        {
            Assert.Contains("not inside a git repository", Assert.Throws<RowLockUsageException>(() => GitProcessClient.Open(dir)).Message);
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    /// <summary>Two branches collide; main gets the newer migration. Leaves HEAD on feature.</summary>
    private void CollidingBranches()
    {
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddInvoices");
        _repo.Commit("Add invoices");
        _repo.Checkout("main");
        _repo.AddMigration("20261122090000_AddOrderStatus");
        _repo.Commit("Add order status (#42)");
        _repo.Checkout("feature");
    }

    [Fact]
    public void Github_test_merge_checkout_is_checked_as_the_branch_tip()
    {
        // actions/checkout on pull_request checks out refs/pull/N/merge: parents = (base tip, branch tip).
        CollidingBranches();
        var branchTip = _repo.Git("rev-parse", "feature").Trim();
        var tree = _repo.Git("rev-parse", "feature^{tree}").Trim();
        var merge = _repo.Git("commit-tree", tree, "-p", "main", "-p", "feature", "-m", "Merge feature into main").Trim();
        _repo.Git("checkout", "-q", "--detach", merge);

        var report = Check();

        Assert.Contains(report.Findings, f => f.Kind == PrCheckKind.OutdatedMigration);
        Assert.Contains(report.Findings, f => f.Kind == PrCheckKind.SnapshotChangedOnBothSides);
        Assert.Equal(branchTip, report.HeadCommit);
        Assert.Contains($"so RowLock checked the branch itself ({branchTip[..7]})", Assert.Single(report.Notes));
    }

    [Fact]
    public void Explicit_head_is_checked_wherever_HEAD_is()
    {
        CollidingBranches();
        _repo.Checkout("main");

        var report = PrChecker.Run(GitProcessClient.Open(_repo.Root), new PrCheckRequest("main", TempRepo.Migrations, null, HeadRef: "feature"));

        Assert.Contains(report.Findings, f => f.Kind == PrCheckKind.OutdatedMigration);
        Assert.Empty(report.Notes);
    }

    [Fact]
    public void Merging_main_into_the_branch_is_not_mistaken_for_a_test_merge()
    {
        // HEAD is "Merge main into feature": first parent is the branch, so it is checked as is.
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261128100000_AddInvoices");
        _repo.Commit("Add invoices");
        _repo.Checkout("main");
        _repo.Write("README.md", "docs");
        _repo.Commit("Docs (#5)");
        _repo.Checkout("feature");
        _repo.Git("merge", "-q", "--no-ff", "main", "-m", "Merge main into feature");

        var report = Check();

        Assert.Empty(report.Notes);
        Assert.Equal(_repo.Git("rev-parse", "HEAD").Trim(), report.HeadCommit);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Lock_rules_analyse_only_migrations_added_on_this_branch()
    {
        // Risky operation already on main: not this PR's concern.
        _repo.AddMigration("20261019000000_OldIndex", up: """        migrationBuilder.CreateIndex(name: "IX_A", table: "Orders", column: "A");""");
        _repo.Commit("Old index (#2)");
        _repo.Checkout("feature", create: true);
        _repo.AddMigration("20261120110000_AddStatusIndex", up: """        migrationBuilder.CreateIndex(name: "IX_Orders_Status", table: "Orders", column: "Status");""");
        _repo.Commit("Index status");

        var withoutRules = PrChecker.Run(GitProcessClient.Open(_repo.Root), new PrCheckRequest("main", TempRepo.Migrations, null));
        Assert.Empty(withoutRules.Findings);

        var report = PrChecker.Run(GitProcessClient.Open(_repo.Root),
            new PrCheckRequest("main", TempRepo.Migrations, null, Core.History.DatabaseProvider.Postgres));

        var f = Assert.Single(report.Findings);
        Assert.Equal(PrCheckKind.LockRisk, f.Kind);
        Assert.Equal(Core.LockRules.LockRisk.Blocks, f.Risk);
        Assert.Equal("Blocks: Creating index IX_Orders_Status on Orders", f.Title);
        Assert.Equal("20261120110000_AddStatusIndex", f.MigrationId);
        Assert.Equal($"{TempRepo.Migrations}/20261120110000_AddStatusIndex.cs", f.File);
        Assert.Equal(5, f.Line);
    }

    [Theory]
    [InlineData("Add order status (#42)", 42)]
    [InlineData("Merge pull request #57 from team/status", 57)]
    [InlineData("Fix #12 in parser", null)]
    [InlineData(null, null)]
    public void Pr_number_parsing(string? subject, int? expected)
    {
        Assert.Equal(expected, PrChecker.PrNumber(subject));
    }
}
