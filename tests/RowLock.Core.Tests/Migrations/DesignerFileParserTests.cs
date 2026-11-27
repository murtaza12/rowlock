using RowLock.Core.Migrations;

namespace RowLock.Core.Tests.Migrations;

public class DesignerFileParserTests
{
    private const string Id = "20261126094500_AddInvoiceDueDate";

    [Fact]
    public void Reads_migration_id_and_context_from_generated_designer_file()
    {
        var (migrations, warnings) = DesignerFileParser.Parse(DesignerSources.Migration(Id), "Migrations/x.Designer.cs");

        var m = Assert.Single(migrations);
        Assert.Equal(new CodeMigration(Id, "AppDbContext", "AppDbContext", "Migrations/x.Designer.cs"), m);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Handles_qualified_attribute_names_and_global_qualified_types()
    {
        const string source = """
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute(typeof(global::Orders.Data.AppDbContext))]
            [global::Microsoft.EntityFrameworkCore.Migrations.Migration("20261002101500_InitialCreate")]
            partial class InitialCreate { }
            """;

        var m = Assert.Single(DesignerFileParser.Parse(source, "f.cs").Migrations);
        Assert.Equal("20261002101500_InitialCreate", m.Id);
        Assert.Equal("AppDbContext", m.ContextName);
        Assert.Equal("Orders.Data.AppDbContext", m.ContextTypeAsWritten);
    }

    [Fact]
    public void Attributes_in_one_list_are_read()
    {
        const string source = """
            [DbContext(typeof(AppDbContext)), Migration("20261002101500_InitialCreate")]
            partial class InitialCreate { }
            """;

        Assert.Equal("20261002101500_InitialCreate", Assert.Single(DesignerFileParser.Parse(source, "f.cs").Migrations).Id);
    }

    [Fact]
    public void Model_snapshot_is_not_a_migration()
    {
        var (migrations, warnings) = DesignerFileParser.Parse(DesignerSources.ModelSnapshot, "f.cs");

        Assert.Empty(migrations);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Unrelated_designer_file_is_ignored_silently()
    {
        const string source = """
            namespace App.Properties {
                [global::System.CodeDom.Compiler.GeneratedCodeAttribute("ResGen", "17.0.0.0")]
                internal class Resources { }
            }
            """;

        var (migrations, warnings) = DesignerFileParser.Parse(source, "f.cs");
        Assert.Empty(migrations);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Text_in_comments_strings_and_inactive_code_is_not_a_migration()
    {
        const string source = """
            // [Migration("20260101000000_Commented")]
            class Notes { string s = "[Migration(\"20260101000000_InString\")]"; }
            #if NEVER_DEFINED
            [DbContext(typeof(AppDbContext))]
            [Migration("20260101000000_Inactive")]
            partial class Inactive { }
            #endif
            """;

        Assert.Empty(DesignerFileParser.Parse(source, "f.cs").Migrations);
    }

    [Fact]
    public void Migration_without_dbcontext_attribute_is_skipped_with_warning()
    {
        const string source = """
            [Migration("20261002101500_InitialCreate")]
            partial class InitialCreate { }
            """;

        var (migrations, warnings) = DesignerFileParser.Parse(source, "f.cs");
        Assert.Empty(migrations);
        Assert.Contains("no [DbContext(typeof(...))]", Assert.Single(warnings).Message);
    }

    [Fact]
    public void Non_literal_migration_id_is_skipped_with_warning()
    {
        const string source = """
            [DbContext(typeof(AppDbContext))]
            [Migration(Ids.Initial)]
            partial class InitialCreate { }
            """;

        var (migrations, warnings) = DesignerFileParser.Parse(source, "f.cs");
        Assert.Empty(migrations);
        Assert.Contains("plain string ID", Assert.Single(warnings).Message);
    }

    [Fact]
    public void Verbatim_string_id_is_read()
    {
        const string source = """
            [DbContext(typeof(AppDbContext))]
            [Migration(@"20261002101500_InitialCreate")]
            partial class InitialCreate { }
            """;

        Assert.Equal("20261002101500_InitialCreate", Assert.Single(DesignerFileParser.Parse(source, "f.cs").Migrations).Id);
    }
}
