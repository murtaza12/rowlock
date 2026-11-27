using RowLock.Core.Migrations;

namespace RowLock.Core.Tests.Migrations;

public class ContextSelectorTests
{
    private static CodeMigration M(string id, string context = "AppDbContext", string? written = null) =>
        new(id, context, written ?? context, $"Migrations/{id}.Designer.cs");

    private static MigrationDiscovery Discovery(params CodeMigration[] migrations) =>
        new(migrations, [], "src/Orders.Api/Migrations");

    [Fact]
    public void Single_context_is_used_without_flag_and_migrations_are_sorted()
    {
        var result = ContextSelector.Select(Discovery(M("20261018143000_B"), M("20261002101500_A")), null);

        Assert.Equal("AppDbContext", result.ContextName);
        Assert.Equal(["20261002101500_A", "20261018143000_B"], result.Migrations.Select(m => m.Id));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Multiple_contexts_without_flag_fail_and_list_them()
    {
        var discovery = Discovery(M("20261002101500_A", "OrdersContext"), M("20261002101500_A", "AuditContext"));

        var ex = Assert.Throws<RowLockUsageException>(() => ContextSelector.Select(discovery, null));

        Assert.Contains("2 DbContexts: AuditContext, OrdersContext", ex.Message);
        Assert.Contains("--context", ex.Message);
    }

    [Fact]
    public void Context_flag_filters_to_that_context()
    {
        var discovery = Discovery(
            M("20261002101500_A", "OrdersContext"),
            M("20261002101600_B", "AuditContext"),
            M("20261003000000_C", "OrdersContext"));

        var result = ContextSelector.Select(discovery, "OrdersContext");

        Assert.Equal(["20261002101500_A", "20261003000000_C"], result.Migrations.Select(m => m.Id));
    }

    [Fact]
    public void Context_flag_accepts_the_name_as_written_in_typeof()
    {
        var discovery = Discovery(
            M("20261002101500_A", "AppDbContext", "Orders.Data.AppDbContext"),
            M("20261002101600_B", "AuditContext"));

        Assert.Equal("AppDbContext", ContextSelector.Select(discovery, "Orders.Data.AppDbContext").ContextName);
        Assert.Equal("AppDbContext", ContextSelector.Select(discovery, "global::Orders.Data.AppDbContext").ContextName);
    }

    [Fact]
    public void Unknown_context_fails_and_lists_available()
    {
        var ex = Assert.Throws<RowLockUsageException>(() =>
            ContextSelector.Select(Discovery(M("20261002101500_A", "OrdersContext")), "Billing"));

        Assert.Contains("'Billing'", ex.Message);
        Assert.Contains("Contexts with migrations: OrdersContext", ex.Message);
    }

    [Fact]
    public void Wrong_case_context_fails_with_hint()
    {
        var ex = Assert.Throws<RowLockUsageException>(() =>
            ContextSelector.Select(Discovery(M("20261002101500_A")), "appdbcontext"));

        Assert.Contains("Did you mean AppDbContext?", ex.Message);
    }

    [Fact]
    public void No_migrations_fails_with_next_step()
    {
        var ex = Assert.Throws<RowLockUsageException>(() => ContextSelector.Select(Discovery(), null));

        Assert.Contains("No EF Core migrations found in src/Orders.Api/Migrations", ex.Message);
        Assert.Contains("--project", ex.Message);
    }

    [Fact]
    public void Duplicate_ids_in_selected_context_produce_warning()
    {
        var result = ContextSelector.Select(Discovery(M("20261002101500_A"), M("20261002101500_A")), null);

        Assert.Contains("defined more than once", Assert.Single(result.Warnings).Message);
    }

    [Fact]
    public void Discovery_warnings_are_passed_through()
    {
        var discovery = new MigrationDiscovery([M("20261002101500_A")], [new DiscoveryWarning("x.cs", "skipped")], "loc");

        Assert.Equal("skipped", Assert.Single(ContextSelector.Select(discovery, null).Warnings).Message);
    }
}
