using RowLock.Core.Status;

namespace RowLock.Core.Tests.Status;

public class MigrationComparerTests
{
    private const string InitialCreate = "20261002101500_InitialCreate";
    private const string AddCustomers = "20261018143000_AddCustomers";
    private const string AddOrders = "20261103090000_AddOrders";
    private const string AddOrderStatus = "20261112161500_AddOrderStatus";
    private const string AddInvoices = "20261120110000_AddInvoices";
    private const string AddInvoiceDueDate = "20261126094500_AddInvoiceDueDate";
    private const string TempIndexTest = "20261125170000_TempIndexTest";
    private const string Hotfix = "20261121083000_HotfixOrderStatusLength";

    private static readonly string[] Code =
        [InitialCreate, AddCustomers, AddOrders, AddOrderStatus, AddInvoices, AddInvoiceDueDate];

    private static StatusReport ParityReport() => MigrationComparer.Compare(Code,
    [
        EnvironmentHistory.Applied("Dev", [.. Code, TempIndexTest]),
        EnvironmentHistory.Applied("Staging", Code[..5]),
        EnvironmentHistory.Applied("UAT", [InitialCreate, AddCustomers, AddOrders, AddOrderStatus, AddInvoiceDueDate]),
        EnvironmentHistory.Applied("Production", [.. Code[..4], Hotfix]),
    ]);

    [Fact]
    public void Parity_summary_matches_website()
    {
        Assert.Equal("4 of 4 environments are out of sync with your code", ParityReport().Summary);
    }

    [Fact]
    public void Parity_findings_match_website_in_order()
    {
        var findings = ParityReport().Findings;

        Assert.Collection(findings,
            f => AssertFinding(f, FindingKind.NotInCode, "Dev", $"Dev has {TempIndexTest}", [TempIndexTest]),
            f => AssertFinding(f, FindingKind.NotInCode, "Production", $"Production has {Hotfix}", [Hotfix]),
            f => AssertFinding(f, FindingKind.Gap, "UAT", $"UAT is missing {AddInvoices}", [AddInvoices]),
            f => AssertFinding(f, FindingKind.Behind, "Staging", "Staging is 1 migration behind", [AddInvoiceDueDate]),
            f => AssertFinding(f, FindingKind.Behind, "Production", "Production is 2 migrations behind", [AddInvoices, AddInvoiceDueDate]));
    }

    [Fact]
    public void Parity_per_environment_classification()
    {
        var envs = ParityReport().Environments.ToDictionary(e => e.Name);

        Assert.Equal(AddInvoiceDueDate, envs["Dev"].Latest);
        Assert.Equal([TempIndexTest], envs["Dev"].NotInCode);
        Assert.Empty(envs["Dev"].Gaps);
        Assert.Empty(envs["Dev"].Pending);

        Assert.Equal(AddInvoices, envs["Staging"].Latest);
        Assert.Equal([AddInvoiceDueDate], envs["Staging"].Pending);

        Assert.Equal(AddInvoiceDueDate, envs["UAT"].Latest);
        Assert.Equal([AddInvoices], envs["UAT"].Gaps);
        Assert.Empty(envs["UAT"].Pending);

        // Hotfix sorts between AddInvoices and AddInvoiceDueDate but is not in code,
        // so it must not move "latest": latest is the highest ID in BOTH code and env.
        Assert.Equal(AddOrderStatus, envs["Production"].Latest);
        Assert.Empty(envs["Production"].Gaps);
        Assert.Equal([AddInvoices, AddInvoiceDueDate], envs["Production"].Pending);
        Assert.Equal([Hotfix], envs["Production"].NotInCode);

        Assert.All(envs.Values, e => Assert.False(e.InSync));
    }

    [Fact]
    public void Parity_rows_are_union_of_ids_sorted_ordinally_with_cell_states()
    {
        var rows = ParityReport().Rows;

        Assert.Equal(
            [InitialCreate, AddCustomers, AddOrders, AddOrderStatus, AddInvoices, Hotfix, TempIndexTest, AddInvoiceDueDate],
            rows.Select(r => r.Id));

        var hotfix = rows.Single(r => r.Id == Hotfix);
        Assert.False(hotfix.InCode);
        Assert.Equal(MigrationState.NotInCode, hotfix.States["Production"]);
        Assert.Equal(MigrationState.Absent, hotfix.States["Dev"]);

        var invoices = rows.Single(r => r.Id == AddInvoices);
        Assert.True(invoices.InCode);
        Assert.Equal(MigrationState.Applied, invoices.States["Dev"]);
        Assert.Equal(MigrationState.Applied, invoices.States["Staging"]);
        Assert.Equal(MigrationState.Gap, invoices.States["UAT"]);
        Assert.Equal(MigrationState.Pending, invoices.States["Production"]);
    }

    [Fact]
    public void Report_is_deterministic_regardless_of_input_order()
    {
        var shuffled = MigrationComparer.Compare(Code.Reverse(),
        [
            EnvironmentHistory.Applied("Dev", new[] { TempIndexTest }.Concat(Code.Reverse())),
            EnvironmentHistory.Applied("Staging", Code[..5].Reverse()),
            EnvironmentHistory.Applied("UAT", [AddInvoiceDueDate, AddOrderStatus, AddOrders, AddCustomers, InitialCreate]),
            EnvironmentHistory.Applied("Production", [Hotfix, .. Code[..4]]),
        ]);

        var expected = ParityReport();
        Assert.Equal(expected.Summary, shuffled.Summary);
        Assert.Equal(expected.Findings.Select(f => f.Title), shuffled.Findings.Select(f => f.Title));
        Assert.Equal(expected.Rows.Select(r => r.Id), shuffled.Rows.Select(r => r.Id));
    }

    [Fact]
    public void All_environments_in_sync()
    {
        var report = MigrationComparer.Compare(Code,
        [
            EnvironmentHistory.Applied("Dev", Code),
            EnvironmentHistory.Applied("Prod", Code),
        ]);

        Assert.Equal("All 2 environments match your code", report.Summary);
        Assert.Collection(report.Findings,
            f => AssertFinding(f, FindingKind.InSync, "Dev", "Dev matches your code", []),
            f => AssertFinding(f, FindingKind.InSync, "Prod", "Prod matches your code", []));
        Assert.Equal(0, report.OutOfSyncCount);
    }

    [Fact]
    public void Empty_environment_has_every_code_migration_pending_and_no_gaps()
    {
        var report = MigrationComparer.Compare(Code, [EnvironmentHistory.Applied("Dev", [])]);
        var dev = report.Environments.Single();

        Assert.Null(dev.Latest);
        Assert.Empty(dev.Gaps);
        Assert.Equal(Code, dev.Pending);
        Assert.Equal("Dev is 6 migrations behind", report.Findings.Single().Title);
        Assert.Equal("1 of 1 environments are out of sync with your code", report.Summary);
    }

    [Fact]
    public void Missing_history_table_means_no_migrations_applied_not_an_error()
    {
        var report = MigrationComparer.Compare(Code, [EnvironmentHistory.NoHistoryTable("Dev")]);
        var dev = report.Environments.Single();

        Assert.Equal(HistoryState.NoHistoryTable, dev.State);
        Assert.True(dev.IsReachable);
        Assert.Equal(Code, dev.Pending);
        Assert.Equal(FindingKind.Behind, report.Findings.Single().Kind);
        Assert.False(report.AllUnreachable);
    }

    [Fact]
    public void Environment_with_only_unknown_migrations_has_no_latest_so_code_is_pending()
    {
        var report = MigrationComparer.Compare(Code, [EnvironmentHistory.Applied("Dev", [TempIndexTest])]);
        var dev = report.Environments.Single();

        Assert.Null(dev.Latest);
        Assert.Empty(dev.Gaps);
        Assert.Equal(Code, dev.Pending);
        Assert.Equal([TempIndexTest], dev.NotInCode);
        Assert.Equal([FindingKind.NotInCode, FindingKind.Behind], report.Findings.Select(f => f.Kind));
    }

    [Fact]
    public void Multiple_gaps_produce_one_finding_each_in_id_order()
    {
        var report = MigrationComparer.Compare(Code,
            [EnvironmentHistory.Applied("UAT", [InitialCreate, AddOrders, AddInvoiceDueDate])]);

        Assert.Equal(
            [$"UAT is missing {AddCustomers}", $"UAT is missing {AddOrderStatus}", $"UAT is missing {AddInvoices}"],
            report.Findings.Select(f => f.Title));
    }

    [Fact]
    public void Unreachable_environment_does_not_stop_others_and_is_not_counted_as_drift()
    {
        var report = MigrationComparer.Compare(Code,
        [
            EnvironmentHistory.Applied("Dev", Code),
            EnvironmentHistory.Unreachable("Prod", "Login failed for server 'prod-sql', database 'Orders'."),
        ]);

        Assert.Equal("All 1 environments match your code", report.Summary);
        Assert.Collection(report.Findings,
            f => Assert.Equal(FindingKind.InSync, f.Kind),
            f =>
            {
                AssertFinding(f, FindingKind.Unreachable, "Prod", "Prod is unreachable", []);
                Assert.Equal("Login failed for server 'prod-sql', database 'Orders'.", f.Body);
            });
        Assert.All(report.Rows, r => Assert.Equal(MigrationState.Unknown, r.States["Prod"]));
        Assert.False(report.AllUnreachable);
    }

    [Fact]
    public void All_unreachable_is_flagged()
    {
        var report = MigrationComparer.Compare(Code,
        [
            EnvironmentHistory.Unreachable("Dev", "Timed out after 15 s."),
            EnvironmentHistory.Unreachable("Prod", "Timed out after 15 s."),
        ]);

        Assert.True(report.AllUnreachable);
        Assert.Equal("No environments could be read", report.Summary); // never a false "All 0 ... match"
    }

    [Fact]
    public void Ids_compare_ordinally_not_culturally()
    {
        // Ordinal: '_' (0x5F) sorts after uppercase letters and digits, before lowercase.
        var code = new[] { "20261002101500_b", "20261002101500_B", "20261002101500_A" };
        var report = MigrationComparer.Compare(code, []);

        Assert.Equal(["20261002101500_A", "20261002101500_B", "20261002101500_b"], report.CodeMigrations);
    }

    [Fact]
    public void Migration_ids_are_case_sensitive()
    {
        var report = MigrationComparer.Compare([InitialCreate], [EnvironmentHistory.Applied("Dev", [InitialCreate.ToUpperInvariant()])]);
        var dev = report.Environments.Single();

        Assert.Equal([InitialCreate], dev.Pending);
        Assert.Equal([InitialCreate.ToUpperInvariant()], dev.NotInCode);
    }

    [Fact]
    public void Duplicate_environment_names_are_rejected_with_clear_message()
    {
        var ex = Assert.Throws<ArgumentException>(() => MigrationComparer.Compare(Code,
            [EnvironmentHistory.Applied("dev", Code), EnvironmentHistory.Applied("Dev", Code)]));

        Assert.Contains("listed more than once", ex.Message);
    }

    private const string AddReports = "20261105080000_AddReports";
    private const string AddReportSchedules = "20261122120000_AddReportSchedules";

    private static readonly Dictionary<string, string> Reporting = new()
    {
        [AddReports] = "ReportingDbContext",
        [AddReportSchedules] = "ReportingDbContext",
    };

    [Fact]
    public void Shared_history_table_other_context_migrations_are_not_findings()
    {
        var report = MigrationComparer.Compare(Code,
            [EnvironmentHistory.Applied("Dev", [.. Code, AddReports, AddReportSchedules])], Reporting);
        var dev = report.Environments.Single();

        Assert.True(dev.InSync);
        Assert.Empty(dev.NotInCode);
        Assert.Equal(Code, dev.Applied);
        Assert.Equal([new OtherContextMigration(AddReports, "ReportingDbContext"), new OtherContextMigration(AddReportSchedules, "ReportingDbContext")], dev.OtherContexts);
        Assert.Equal("All 1 environments match your code", report.Summary);
        Assert.Equal(FindingKind.InSync, Assert.Single(report.Findings).Kind);
        Assert.DoesNotContain(report.Rows, r => r.Id == AddReports || r.Id == AddReportSchedules);
    }

    [Fact]
    public void Other_context_migrations_do_not_move_latest_or_create_gaps()
    {
        // AddReportSchedules sorts after AddInvoices; it must not turn the pending AddInvoiceDueDate into anything else.
        var report = MigrationComparer.Compare(Code,
            [EnvironmentHistory.Applied("Staging", [.. Code[..5], AddReportSchedules])], Reporting);
        var staging = report.Environments.Single();

        Assert.Equal(AddInvoices, staging.Latest);
        Assert.Empty(staging.Gaps);
        Assert.Equal([AddInvoiceDueDate], staging.Pending);
    }

    [Fact]
    public void Genuine_hotfix_is_still_not_in_code_with_shared_history_table()
    {
        var report = MigrationComparer.Compare(Code,
            [EnvironmentHistory.Applied("Production", [.. Code, AddReports, Hotfix])], Reporting);
        var prod = report.Environments.Single();

        Assert.Equal([Hotfix], prod.NotInCode);
        Assert.Equal([new OtherContextMigration(AddReports, "ReportingDbContext")], prod.OtherContexts);
        AssertFinding(Assert.Single(report.Findings), FindingKind.NotInCode, "Production", $"Production has {Hotfix}", [Hotfix]);
        Assert.Contains(report.Rows, r => r.Id == Hotfix && r.States["Production"] == MigrationState.NotInCode);
    }

    [Fact]
    public void Other_context_map_entries_that_are_also_in_code_stay_in_the_comparison()
    {
        var report = MigrationComparer.Compare(Code,
            [EnvironmentHistory.Applied("Dev", Code)], new Dictionary<string, string> { [InitialCreate] = "ReportingDbContext" });
        var dev = report.Environments.Single();

        Assert.True(dev.InSync);
        Assert.Contains(InitialCreate, dev.Applied);
        Assert.Empty(dev.OtherContexts);
    }

    [Theory]
    [InlineData(new[] { "ReportingDbContext" }, "Ignored 1 migration that belongs to ReportingDbContext.")]
    [InlineData(new[] { "ReportingDbContext", "ReportingDbContext", "ReportingDbContext" }, "Ignored 3 migrations that belong to ReportingDbContext.")]
    [InlineData(new[] { "ReportingDbContext", "AuditDbContext" }, "Ignored 2 migrations that belong to AuditDbContext and ReportingDbContext.")]
    [InlineData(new[] { "C", "A", "B" }, "Ignored 3 migrations that belong to A, B and C.")]
    public void Ignored_other_contexts_line(string[] contexts, string expected)
    {
        var ignored = contexts.Select((c, i) => new OtherContextMigration($"2026110{i}000000_M{i}", c)).ToList();

        Assert.Equal(expected, FindingText.IgnoredOtherContexts(ignored));
    }

    [Fact]
    public void No_ignored_other_contexts_means_no_line()
    {
        Assert.Null(FindingText.IgnoredOtherContexts([]));
    }

    private static void AssertFinding(Finding f, FindingKind kind, string env, string title, string[] ids)
    {
        Assert.Equal(kind, f.Kind);
        Assert.Equal(env, f.Environment);
        Assert.Equal(title, f.Title);
        Assert.Equal(ids, f.MigrationIds);
    }
}
