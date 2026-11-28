using System.Text.Json;
using RowLock.Cli.PrCheck;
using RowLock.Core;
using RowLock.Core.Migrations;
using RowLock.Core.PrCheck;

namespace RowLock.Cli.Tests;

public class PrCheckRenderersTests
{
    private static readonly CodeMigration Added = new("20261120110000_AddInvoices", "AppDbContext", "AppDbContext", "Migrations/20261120110000_AddInvoices.Designer.cs");

    private static PrCheckReport Report(params PrFinding[] findings) =>
        new("origin/main", "b1", "h1", "m1", "AppDbContext", [Added], findings, []);

    private static readonly PrFinding Outdated = new(
        PrCheckKind.OutdatedMigration, Added.Id, "Migrations/20261120110000_AddInvoices.cs",
        "20261120110000_AddInvoices was created without 20261122090000_AddOrderStatus from origin/main",
        "origin/main has 20261122090000_AddOrderStatus (#42), which this branch doesn't have.",
        "Run `dotnet ef migrations add AddInvoices` again.",
        ["20261122090000_AddOrderStatus"]);

    private static readonly PrFinding SnapshotBoth = new(
        PrCheckKind.SnapshotChangedOnBothSides, null, "Migrations/AppDbContextModelSnapshot.cs",
        "Migrations/AppDbContextModelSnapshot.cs changed on this branch and on origin/main", "body", "fix", []);

    [Fact]
    public void Markdown_starts_with_marker_and_groups_by_check()
    {
        var md = PrCheckRenderers.Markdown(Report(Outdated, SnapshotBoth));

        Assert.StartsWith("<!-- rowlock -->\n**RowLock found 2 migration issues against `origin/main`.**\n", md);
        Assert.Contains("#### Outdated migration", md);
        Assert.Contains("#### Model snapshot changed on both sides", md);
        Assert.Contains("- **20261120110000_AddInvoices was created without 20261122090000_AddOrderStatus from origin/main** (`Migrations/20261120110000_AddInvoices.cs`)<br>", md);
        Assert.Contains("**Fix:** Run `dotnet ef migrations add AddInvoices` again.", md);
        Assert.True(md.IndexOf("#### Outdated", StringComparison.Ordinal) < md.IndexOf("#### Model snapshot", StringComparison.Ordinal));
        Assert.DoesNotContain('\r', md);
    }

    [Fact]
    public void Clean_markdown_is_short_and_still_has_the_marker()
    {
        Assert.Equal(
            "<!-- rowlock -->\n**No migration conflicts found.** Checked 1 migration added on this branch against `origin/main`.\n",
            PrCheckRenderers.Markdown(Report()));
    }

    [Fact]
    public void Text_strips_markdown_code_ticks()
    {
        var text = PrCheckRenderers.Text(Report(Outdated));

        Assert.StartsWith("RowLock found 1 migration issue against origin/main\n", text);
        Assert.Contains("    Fix: Run dotnet ef migrations add AddInvoices again.", text);
    }

    [Fact]
    public void Json_shape()
    {
        using var doc = JsonDocument.Parse(PrCheckRenderers.Json(Report(Outdated, SnapshotBoth)));
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("origin/main", root.GetProperty("base").GetString());
        Assert.Equal("m1", root.GetProperty("mergeBase").GetString());
        Assert.Equal(Added.Id, root.GetProperty("addedMigrations")[0].GetProperty("id").GetString());
        var first = root.GetProperty("findings")[0];
        Assert.Equal("outdated", first.GetProperty("check").GetString());
        Assert.Equal("Run dotnet ef migrations add AddInvoices again.", first.GetProperty("fix").GetString());
        Assert.Equal("snapshot", root.GetProperty("findings")[1].GetProperty("check").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("findings")[1].GetProperty("migrationId").ValueKind);
    }

    [Fact]
    public void Fail_on_parsing()
    {
        Assert.Equal(["order", "outdated"], PrCheckCommand.ParseFailOn("outdated, order").Order());
        Assert.Equal(["lock-blocks", "lock-breaks", "lock-warning", "order", "outdated", "snapshot"], PrCheckCommand.ParseFailOn("any").Order());
        Assert.Empty(PrCheckCommand.ParseFailOn(null));
        Assert.Contains("lock-blocks, lock-breaks, lock-warning, lock-check, any", Assert.Throws<RowLockUsageException>(() => PrCheckCommand.ParseFailOn("lock")).Message);
    }

    [Fact]
    public void Lock_findings_show_line_risk_and_fail_on_key()
    {
        var lockFinding = new PrFinding(PrCheckKind.LockRisk, Added.Id, "Migrations/20261120110000_AddInvoices.cs",
            "Blocks: Creating index IX_Orders_Status on Orders", "body", "fix", [], Core.LockRules.LockRisk.Blocks, 14);

        Assert.Contains("(`Migrations/20261120110000_AddInvoices.cs:14`)", PrCheckRenderers.Markdown(Report(lockFinding)));
        Assert.Contains("#### Lock risk", PrCheckRenderers.Markdown(Report(lockFinding)));
        Assert.Equal("lock-blocks", PrCheckRenderers.FailOnKey(lockFinding));
        Assert.Equal("outdated", PrCheckRenderers.FailOnKey(Outdated));

        using var doc = JsonDocument.Parse(PrCheckRenderers.Json(Report(lockFinding)));
        var f = doc.RootElement.GetProperty("findings")[0];
        Assert.Equal("lock", f.GetProperty("check").GetString());
        Assert.Equal("blocks", f.GetProperty("risk").GetString());
        Assert.Equal(14, f.GetProperty("line").GetInt32());
    }
}
