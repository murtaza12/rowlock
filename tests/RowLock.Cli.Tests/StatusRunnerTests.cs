using System.Text.Json;
using RowLock.Cli.Config;
using RowLock.Cli.Rendering;
using RowLock.Cli.Status;
using RowLock.Core.History;
using RowLock.Core.Migrations;
using RowLock.Core.Status;
using Spectre.Console;

namespace RowLock.Cli.Tests;

public class StatusRunnerTests
{
    private const string InitialCreate = "20261002101500_InitialCreate";
    private const string AddCustomers = "20261018143000_AddCustomers";
    private const string AddOrders = "20261103090000_AddOrders";
    private const string AddOrderStatus = "20261112161500_AddOrderStatus";
    private const string AddInvoices = "20261120110000_AddInvoices";
    private const string AddInvoiceDueDate = "20261126094500_AddInvoiceDueDate";
    private const string TempIndexTest = "20261125170000_TempIndexTest";
    private const string Hotfix = "20261121083000_HotfixOrderStatusLength";

    private static readonly string[] Code = [InitialCreate, AddCustomers, AddOrders, AddOrderStatus, AddInvoices, AddInvoiceDueDate];

    private static readonly Dictionary<string, string[]> ParityApplied = new()
    {
        ["Dev"] = [.. Code, TempIndexTest],
        ["Staging"] = Code[..5],
        ["UAT"] = [InitialCreate, AddCustomers, AddOrders, AddOrderStatus, AddInvoiceDueDate],
        ["Production"] = [.. Code[..4], Hotfix],
    };

    private sealed class FakeSource(params string[] ids) : IMigrationSource
    {
        public MigrationDiscovery Discover() => new(
            ids.Select(id => new CodeMigration(id, "AppDbContext", "AppDbContext", $"Migrations/{id}.Designer.cs")).ToList(), [], "Migrations");
    }

    private sealed class FakeReader(IReadOnlyDictionary<string, string[]> applied) : IHistoryReader
    {
        public DatabaseProvider Provider => DatabaseProvider.SqlServer;

        public Task<EnvironmentHistory> ReadAsync(EnvironmentTarget target, CancellationToken cancellationToken) =>
            Task.FromResult(target.ConnectionString == "dead"
                ? EnvironmentHistory.Unreachable(target.Name, "Could not read server 'x', database 'y': nope")
                : EnvironmentHistory.Applied(target.Name, applied[target.Name]));
    }

    private static StatusOptions Options(FailOn failOn = FailOn.None, params (string Name, string Label)[] envs) => new(
        "proj", "Migrations", null,
        (envs.Length == 0 ? [("dev", "Dev"), ("staging", "Staging"), ("uat", "UAT"), ("prod", "Production")] : envs)
            .Select(e => new ResolvedEnvironment(e.Name, e.Label, DatabaseProvider.SqlServer, "ROWLOCK_" + e.Name.ToUpperInvariant(), null, null))
            .ToList(),
        OutputFormat.Table, failOn);

    private static Task<StatusView> Parity(StatusOptions? options = null, Func<string, string?>? env = null) =>
        new StatusRunner(_ => new FakeSource(Code), new EnvironmentsReader([new FakeReader(ParityApplied)]), env ?? (_ => "cs"))
            .BuildAsync(options ?? Options(), CancellationToken.None);

    [Fact]
    public async Task Parity_markdown_golden()
    {
        var markdown = MarkdownRenderer.Render(await Parity());

        const string expected = """
            **4 of 4 environments are out of sync with your code**

            | Migration | Code | Dev | Staging | UAT | Production |
            |---|---|---|---|---|---|
            | `20261002101500_InitialCreate` | yes | applied | applied | applied | applied |
            | `20261018143000_AddCustomers` | yes | applied | applied | applied | applied |
            | `20261103090000_AddOrders` | yes | applied | applied | applied | applied |
            | `20261112161500_AddOrderStatus` | yes | applied | applied | applied | applied |
            | `20261120110000_AddInvoices` | yes | applied | applied | gap | pending |
            | `20261121083000_HotfixOrderStatusLength` | missing |  |  |  | not in code |
            | `20261125170000_TempIndexTest` | missing | not in code |  |  |  |
            | `20261126094500_AddInvoiceDueDate` | yes | applied | pending | applied | pending |

            - **Not in code:** Dev has 20261125170000_TempIndexTest. 20261125170000_TempIndexTest is applied to Dev but is not in your code. It came from another branch, a local experiment or a manual hotfix. Commit it or remove it before the next deploy.
            - **Not in code:** Production has 20261121083000_HotfixOrderStatusLength. 20261121083000_HotfixOrderStatusLength is applied to Production but is not in your code. It came from another branch, a local experiment or a manual hotfix. Commit it or remove it before the next deploy.
            - **Gap:** UAT is missing 20261120110000_AddInvoices. UAT has newer migrations applied but not 20261120110000_AddInvoices. The next update will apply it on top of a schema it wasn't written for.
            - **Behind:** Staging is 1 migration behind. Not applied yet: 20261126094500_AddInvoiceDueDate.
            - **Behind:** Production is 2 migrations behind. Not applied yet: 20261120110000_AddInvoices, 20261126094500_AddInvoiceDueDate.

            """;

        Assert.Equal(expected.ReplaceLineEndings("\n"), markdown);
    }

    [Fact]
    public async Task Parity_json_has_the_documented_shape()
    {
        using var doc = JsonDocument.Parse(JsonRenderer.Render(await Parity()));
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("AppDbContext", root.GetProperty("context").GetString());
        Assert.Equal("4 of 4 environments are out of sync with your code", root.GetProperty("summary").GetString());
        Assert.Equal(4, root.GetProperty("outOfSyncCount").GetInt32());
        Assert.Equal(6, root.GetProperty("code").GetArrayLength());

        var prod = root.GetProperty("environments")[3];
        Assert.Equal("prod", prod.GetProperty("name").GetString());
        Assert.Equal("Production", prod.GetProperty("label").GetString());
        Assert.Equal("sqlserver", prod.GetProperty("provider").GetString());
        Assert.Equal("read", prod.GetProperty("state").GetString());
        Assert.Equal(AddOrderStatus, prod.GetProperty("latest").GetString());
        Assert.Equal(JsonValueKind.Null, prod.GetProperty("reason").ValueKind);

        var invoices = root.GetProperty("migrations").EnumerateArray().Single(m => m.GetProperty("id").GetString() == AddInvoices);
        Assert.Equal("gap", invoices.GetProperty("environments").GetProperty("uat").GetString());
        Assert.Equal("pending", invoices.GetProperty("environments").GetProperty("prod").GetString());

        var kinds = root.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("kind").GetString());
        Assert.Equal(["not-in-code", "not-in-code", "gap", "behind", "behind"], kinds);
        Assert.Equal("prod", root.GetProperty("findings")[1].GetProperty("environment").GetString());
    }

    [Fact]
    public async Task Json_is_byte_identical_between_runs_and_uses_lf()
    {
        var a = JsonRenderer.Render(await Parity());
        var b = JsonRenderer.Render(await Parity());

        Assert.Equal(a, b);
        Assert.DoesNotContain('\r', a);
    }

    [Theory]
    [InlineData(FailOn.None, ExitCodes.Ok)]
    [InlineData(FailOn.NotInCode, ExitCodes.DriftMatchedFailOn)]
    [InlineData(FailOn.Gap, ExitCodes.DriftMatchedFailOn)]
    [InlineData(FailOn.Behind, ExitCodes.DriftMatchedFailOn)]
    [InlineData(FailOn.Unreachable, ExitCodes.Ok)]
    public async Task Exit_code_follows_fail_on(FailOn failOn, int expected)
    {
        Assert.Equal(expected, ExitCodes.For((await Parity()).Report, failOn));
    }

    [Fact]
    public async Task Fail_on_gap_does_not_trip_when_only_behind()
    {
        var view = await Parity(Options(FailOn.Gap, ("staging", "Staging")));

        Assert.Equal(ExitCodes.Ok, ExitCodes.For(view.Report, FailOn.Gap));
        Assert.Equal(ExitCodes.DriftMatchedFailOn, ExitCodes.For(view.Report, FailOn.Behind));
    }

    [Fact]
    public async Task Missing_environment_variable_is_unreachable_with_next_step_and_others_still_read()
    {
        var view = await Parity(env: name => name == "ROWLOCK_PROD" ? null : "cs");

        var prod = view.Report.Environments[3];
        Assert.Equal(HistoryState.Unreachable, prod.State);
        Assert.Equal("Environment variable ROWLOCK_PROD is not set. Set it to this environment's connection string.", prod.UnreachableReason);
        Assert.All(view.Report.Environments.Take(3), e => Assert.Equal(HistoryState.Read, e.State));
        Assert.Equal("3 of 3 environments are out of sync with your code", view.Report.Summary);
        Assert.Equal(ExitCodes.DriftMatchedFailOn, ExitCodes.For(view.Report, FailOn.Unreachable));
    }

    [Fact]
    public async Task Every_environment_unreachable_exits_3()
    {
        var view = await Parity(env: name => name == "ROWLOCK_DEV" ? "dead" : null);

        Assert.True(view.Report.AllUnreachable);
        Assert.Equal(ExitCodes.AllUnreachable, ExitCodes.For(view.Report, FailOn.None));
        Assert.Equal(ExitCodes.AllUnreachable, ExitCodes.For(view.Report, FailOn.NotInCode));
    }

    [Fact]
    public async Task Table_renders_rows_summary_and_findings()
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 160;

        TableRenderer.Render(await Parity(), console);
        var text = writer.ToString();

        Assert.Contains("AppDbContext: 6 migration(s) in code", text);
        Assert.Contains("Production", text);
        Assert.Contains("not in code", text);
        Assert.Contains("4 of 4 environments are out of sync with your code", text);
        Assert.Contains("Gap: UAT is missing 20261120110000_AddInvoices", text);
    }

    private const string AddReports = "20261105080000_AddReports";
    private const string AddReportSchedules = "20261122120000_AddReportSchedules";
    private const string AddAuditLog = "20261110090000_AddAuditLog";

    /// <summary>AppDbContext (the parity code) plus ReportingDbContext and AuditDbContext migrations in the same project.</summary>
    private sealed class MultiContextSource : IMigrationSource
    {
        public MigrationDiscovery Discover() => new(
            Code.Select(id => M(id, "AppDbContext"))
                .Append(M(AddReports, "ReportingDbContext"))
                .Append(M(AddReportSchedules, "ReportingDbContext"))
                .Append(M(AddAuditLog, "AuditDbContext"))
                .ToList(),
            [],
            "Migrations");

        private static CodeMigration M(string id, string context) => new(id, context, context, $"Migrations/{context}/{id}.Designer.cs");
    }

    private static Task<StatusView> SharedTable(Dictionary<string, string[]> applied, params (string Name, string Label)[] envs) =>
        new StatusRunner(_ => new MultiContextSource(), new EnvironmentsReader([new FakeReader(applied)]), _ => "cs")
            .BuildAsync(Options(FailOn.None, envs) with { Context = "AppDbContext" }, CancellationToken.None);

    [Fact]
    public async Task Shared_history_table_with_two_contexts_has_no_false_finding()
    {
        var view = await SharedTable(new() { ["Dev"] = [.. Code, AddReports, AddReportSchedules] }, ("dev", "Dev"));

        Assert.Equal("All 1 environments match your code", view.Report.Summary);
        Assert.Equal(FindingKind.InSync, Assert.Single(view.Report.Findings).Kind);
        Assert.Equal(ExitCodes.Ok, ExitCodes.For(view.Report, FailOn.NotInCode));
        Assert.Equal(Code, view.Report.Rows.Select(r => r.Id));

        using var doc = JsonDocument.Parse(JsonRenderer.Render(view));
        var others = doc.RootElement.GetProperty("environments")[0].GetProperty("otherContexts");
        Assert.Equal(2, others.GetArrayLength());
        Assert.Equal(AddReports, others[0].GetProperty("id").GetString());
        Assert.Equal("ReportingDbContext", others[0].GetProperty("context").GetString());
        Assert.Empty(doc.RootElement.GetProperty("environments")[0].GetProperty("notInCode").EnumerateArray());

        var markdown = MarkdownRenderer.Render(view);
        Assert.Contains("\n\n_Ignored 2 migrations that belong to ReportingDbContext._\n\n", markdown);
        Assert.DoesNotContain(AddReports, markdown);
        Assert.DoesNotContain("Not in code", markdown);
    }

    [Fact]
    public async Task Shared_history_table_still_flags_a_genuine_hotfix()
    {
        var view = await SharedTable(
            new() { ["Production"] = [.. Code, AddReports, AddAuditLog, Hotfix] },
            ("prod", "Production"));

        var finding = Assert.Single(view.Report.Findings);
        Assert.Equal(FindingKind.NotInCode, finding.Kind);
        Assert.Equal($"Production has {Hotfix}", finding.Title);
        Assert.Equal(ExitCodes.DriftMatchedFailOn, ExitCodes.For(view.Report, FailOn.NotInCode));
        Assert.Equal([Hotfix], view.Report.Environments[0].NotInCode);

        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 160;
        TableRenderer.Render(view, console);
        var text = writer.ToString();

        Assert.Contains("Ignored 2 migrations that belong to AuditDbContext and ReportingDbContext.", text);
        Assert.Contains("Not in code: Production has " + Hotfix, text);
        Assert.DoesNotContain(AddAuditLog, text);
    }

    [Fact]
    public async Task No_other_contexts_means_no_ignored_line()
    {
        var markdown = MarkdownRenderer.Render(await Parity());

        Assert.DoesNotContain("Ignored", markdown);
    }

    [Fact]
    public void Json_and_markdown_keep_warnings_off_stdout()
    {
        var view = new StatusView(
            MigrationComparer.Compare(Code, [EnvironmentHistory.Applied("Dev", Code)]),
            "AppDbContext",
            [new ResolvedEnvironment("dev", "Dev", DatabaseProvider.SqlServer, "X", null, null)],
            [new DiscoveryWarning("Migrations/x.Designer.cs", "skipped")]);

        foreach (var format in new[] { OutputFormat.Json, OutputFormat.Markdown })
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            StatusRunner.Render(view, format, stdout, stderr, AnsiConsole.Console);

            Assert.Contains("warning: Migrations/x.Designer.cs: skipped", stderr.ToString());
            if (format == OutputFormat.Json)
            {
                // Structured copy inside the JSON; stdout is still one valid document.
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.Equal("skipped", doc.RootElement.GetProperty("warnings")[0].GetProperty("message").GetString());
            }
            else
            {
                Assert.DoesNotContain("skipped", stdout.ToString());
            }
        }
    }
}
