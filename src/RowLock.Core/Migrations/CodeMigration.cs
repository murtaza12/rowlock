namespace RowLock.Core.Migrations;

/// <summary>A migration found in source code.</summary>
/// <param name="Id">The value of <c>[Migration("…")]</c>, e.g. <c>20261126094500_AddInvoiceDueDate</c>.</param>
/// <param name="ContextName">Simple type name from <c>[DbContext(typeof(…))]</c>, e.g. <c>AppDbContext</c>.</param>
/// <param name="ContextTypeAsWritten">The type as written in source, e.g. <c>Orders.Data.AppDbContext</c>.</param>
/// <param name="FilePath">Path of the Designer file, relative to the project, with forward slashes.</param>
public sealed record CodeMigration(string Id, string ContextName, string ContextTypeAsWritten, string FilePath);

/// <summary>Something in a migration file RowLock could not use. Shown to the user; never fatal on its own.</summary>
public sealed record DiscoveryWarning(string FilePath, string Message);

public sealed record MigrationDiscovery(
    IReadOnlyList<CodeMigration> Migrations,
    IReadOnlyList<DiscoveryWarning> Warnings,
    string SearchedLocation);

public interface IMigrationSource
{
    /// <exception cref="RowLockUsageException">The project or migrations folder does not exist.</exception>
    MigrationDiscovery Discover();
}
