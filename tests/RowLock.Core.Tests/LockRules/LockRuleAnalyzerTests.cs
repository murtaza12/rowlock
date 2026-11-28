using RowLock.Core.History;
using RowLock.Core.LockRules;

namespace RowLock.Core.Tests.LockRules;

public class LockRuleAnalyzerTests
{
    private const DatabaseProvider Sql = DatabaseProvider.SqlServer;
    private const DatabaseProvider Pg = DatabaseProvider.Postgres;

    /// <summary>Wraps Up() body code the way `dotnet ef migrations add` lays out a migration file.</summary>
    private static string Migration(string up, string down = "") => $$"""
        using Microsoft.EntityFrameworkCore.Migrations;

        #nullable disable

        namespace Orders.Api.Migrations
        {
            /// <inheritdoc />
            public partial class Change : Migration
            {
                /// <inheritdoc />
                protected override void Up(MigrationBuilder migrationBuilder)
                {
        {{up}}
                }

                /// <inheritdoc />
                protected override void Down(MigrationBuilder migrationBuilder)
                {
        {{down}}
                }
            }
        }
        """;

    private static IReadOnlyList<LockFinding> Analyze(string up, DatabaseProvider provider = Sql, string down = "") =>
        LockRuleAnalyzer.Analyze(Migration(up, down), provider);

    private static LockFinding Single(string up, DatabaseProvider provider = Sql) => Assert.Single(Analyze(up, provider));

    // ---------- AlterColumn ----------

    [Theory]
    [InlineData(Sql)]
    [InlineData(Pg)]
    public void AlterColumn_clr_type_change_blocks(DatabaseProvider provider)
    {
        var f = Single("""
                    migrationBuilder.AlterColumn<long>(
                        name: "Quantity",
                        table: "OrderLines",
                        type: "bigint",
                        nullable: false,
                        oldClrType: typeof(int),
                        oldType: "int");
            """, provider);

        Assert.Equal(LockRisk.Blocks, f.Risk);
        Assert.Equal("Changing OrderLines.Quantity from int to long", f.Title);
        Assert.Equal("OrderLines", f.Table);
    }

    [Fact]
    public void AlterColumn_widening_string_is_safe()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Status",
                        table: "Orders",
                        type: "nvarchar(100)",
                        maxLength: 100,
                        nullable: false,
                        oldClrType: typeof(string),
                        oldType: "nvarchar(50)",
                        oldMaxLength: 50);
            """));
    }

    [Fact]
    public void AlterColumn_widening_to_max_is_safe()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Notes", table: "Orders", type: "nvarchar(max)", nullable: true,
                        oldClrType: typeof(string), oldType: "nvarchar(500)", oldMaxLength: 500, oldNullable: true);
            """));
    }

    [Fact]
    public void AlterColumn_varchar_to_text_on_postgres_is_safe()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Notes", table: "orders", type: "text", nullable: false,
                        oldClrType: typeof(string), oldType: "character varying(500)", oldMaxLength: 500);
            """, Pg));
    }

    [Fact]
    public void AlterColumn_narrowing_string_warns_with_provider_specific_check()
    {
        var sql = Single("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Status", table: "Orders", type: "nvarchar(20)", maxLength: 20, nullable: false,
                        oldClrType: typeof(string), oldType: "nvarchar(50)", oldMaxLength: 50);
            """);
        Assert.Equal(LockRisk.Warning, sql.Risk);
        Assert.Equal("Shortening Orders.Status from 50 characters to 20 characters", sql.Title);
        Assert.Contains("MAX(LEN(Status))", sql.Fix);

        var pg = Single("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Status", table: "orders", type: "character varying(20)", maxLength: 20, nullable: false,
                        oldClrType: typeof(string), oldType: "character varying(50)", oldMaxLength: 50);
            """, Pg);
        Assert.Contains("MAX(length(Status))", pg.Fix);
    }

    [Fact]
    public void AlterColumn_nullable_to_not_null_warns()
    {
        // The shape EF generates for making a required string out of an optional one.
        var f = Single("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Name",
                        table: "Customers",
                        type: "nvarchar(max)",
                        nullable: false,
                        defaultValue: "",
                        oldClrType: typeof(string),
                        oldType: "nvarchar(max)",
                        oldNullable: true);
            """);

        Assert.Equal(LockRisk.Warning, f.Risk);
        Assert.Equal("Making Customers.Name NOT NULL", f.Title);
        Assert.DoesNotContain("PostgreSQL", f.Fix);

        // EF backfills NULLs when there is a default (checked with dotnet ef migrations script), so it doesn't fail on them.
        Assert.Contains("first sets existing NULLs to the default with one UPDATE", f.Body);
        Assert.DoesNotContain("fails if any row is NULL", f.Body);
    }

    [Fact]
    public void AlterColumn_not_null_without_default_fails_on_nulls()
    {
        var f = Single("""
                    migrationBuilder.AlterColumn<int>(
                        name: "Priority", table: "Orders", type: "int", nullable: false,
                        oldClrType: typeof(int), oldType: "int", oldNullable: true);
            """);

        Assert.Contains("fails if any row is NULL", f.Body);
    }

    [Fact]
    public void AlterColumn_not_null_on_postgres_mentions_check_constraint_trick()
    {
        var f = Single("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Name", table: "customers", type: "text", nullable: false, defaultValue: "",
                        oldClrType: typeof(string), oldType: "text", oldNullable: true);
            """, Pg);

        Assert.Contains("PostgreSQL 12+", f.Fix);
    }

    [Fact]
    public void AlterColumn_making_nullable_is_safe()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Phone", table: "Customers", type: "nvarchar(max)", nullable: true,
                        oldClrType: typeof(string), oldType: "nvarchar(max)");
            """));
    }

    [Fact]
    public void AlterColumn_narrowing_and_not_null_reports_one_finding_with_both_reasons()
    {
        var f = Single("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Code", table: "Products", type: "nvarchar(10)", maxLength: 10, nullable: false, defaultValue: "",
                        oldClrType: typeof(string), oldType: "nvarchar(50)", oldMaxLength: 50, oldNullable: true);
            """);

        Assert.Equal(LockRisk.Warning, f.Risk);
        Assert.Contains("fails if any value is longer", f.Body);
        Assert.Contains("sets existing NULLs to the default", f.Body);
    }

    [Theory]
    [InlineData("""type: "varchar(50)", maxLength: 50, nullable: false, oldClrType: typeof(string), oldType: "nvarchar(50)", oldMaxLength: 50""")]
    [InlineData("""type: "decimal(18,4)", nullable: false, oldClrType: typeof(decimal), oldType: "decimal(18,2)" """)]
    [InlineData("""type: "int", nullable: false, defaultValue: 1, oldClrType: typeof(int), oldType: "int" """)]
    public void AlterColumn_unclear_changes_are_check(string args)
    {
        var clr = args.Contains("decimal") ? "decimal" : args.Contains("\"int\"") ? "int" : "string";
        var f = Single($$"""
                    migrationBuilder.AlterColumn<{{clr}}>(name: "C", table: "T", {{args}});
            """);

        Assert.Equal(LockRisk.Check, f.Risk);
    }

    [Fact]
    public void AlterColumn_max_to_fixed_length_without_maxLength_args_is_narrowing()
    {
        // Real EF Core 10 output when an index is added to a string column: nvarchar(max) → nvarchar(450), no maxLength args.
        var f = Single("""
                    migrationBuilder.AlterColumn<string>(
                        name: "Email",
                        table: "Customers",
                        type: "nvarchar(450)",
                        nullable: false,
                        oldClrType: typeof(string),
                        oldType: "nvarchar(max)");
            """);

        Assert.Equal(LockRisk.Warning, f.Risk);
        Assert.Equal("Shortening Customers.Email from unlimited to 450 characters", f.Title);
    }

    [Fact]
    public void AlterColumn_system_type_names_match_keywords()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.AlterColumn<System.String>(
                        name: "S", table: "T", type: "nvarchar(100)", maxLength: 100, nullable: false,
                        oldClrType: typeof(string), oldType: "nvarchar(50)", oldMaxLength: 50);
            """));
    }

    // ---------- CreateIndex ----------

    [Fact]
    public void CreateIndex_blocks_on_postgres_and_suggests_concurrently()
    {
        var f = Single("""
                    migrationBuilder.CreateIndex(
                        name: "IX_orders_status",
                        table: "orders",
                        column: "status");
            """, Pg);

        Assert.Equal(LockRisk.Blocks, f.Risk);
        Assert.Contains("IsCreatedConcurrently", f.Fix);
    }

    [Fact]
    public void CreateIndex_concurrently_is_safe_on_postgres()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.CreateIndex(
                        name: "IX_orders_status",
                        table: "orders",
                        column: "status")
                        .Annotation("Npgsql:CreatedConcurrently", true);
            """, Pg));
    }

    [Fact]
    public void CreateIndex_warns_on_sql_server_and_suggests_online()
    {
        var f = Single("""
                    migrationBuilder.CreateIndex(
                        name: "IX_Orders_Status",
                        table: "Orders",
                        column: "Status");
            """);

        Assert.Equal(LockRisk.Warning, f.Risk);
        Assert.Contains("IsCreatedOnline", f.Fix);
    }

    [Fact]
    public void CreateIndex_online_is_safe_on_sql_server_but_wrong_provider_annotation_is_not()
    {
        const string online = """
                    migrationBuilder.CreateIndex(name: "IX_Orders_Status", table: "Orders", column: "Status")
                        .Annotation("SqlServer:Online", true);
            """;

        Assert.Empty(Analyze(online));
        Assert.Equal(LockRisk.Blocks, Single(online, Pg).Risk);
    }

    [Fact]
    public void Unique_index_also_warns_about_duplicates_even_when_online()
    {
        var offline = Single("""
                    migrationBuilder.CreateIndex(name: "IX_Customers_Email", table: "Customers", column: "Email", unique: true);
            """);
        Assert.Contains("duplicate values", offline.Body);

        var online = Single("""
                    migrationBuilder.CreateIndex(name: "IX_Customers_Email", table: "Customers", column: "Email", unique: true)
                        .Annotation("SqlServer:Online", true);
            """);
        Assert.Equal(LockRisk.Warning, online.Risk);
        Assert.Contains("duplicate values", online.Body);
    }

    // ---------- Breaks deploy ----------

    [Theory]
    [InlineData("""migrationBuilder.DropColumn(name: "Fax", table: "Customers");""", "Dropping column Fax from Customers")]
    [InlineData("""migrationBuilder.DropTable(name: "LegacyOrders");""", "Dropping table LegacyOrders")]
    [InlineData("""migrationBuilder.RenameColumn(name: "Name", table: "Customers", newName: "FullName");""", "Renaming Customers.Name to FullName")]
    [InlineData("""migrationBuilder.RenameTable(name: "Order", newName: "Orders");""", "Renaming table Order to Orders")]
    public void Drops_and_renames_break_rolling_deploys(string code, string title)
    {
        var f = Single("            " + code);

        Assert.Equal(LockRisk.BreaksDeploy, f.Risk);
        Assert.Equal(title, f.Title);
    }

    // ---------- AddColumn ----------

    [Theory]
    [InlineData(Sql)]
    [InlineData(Pg)]
    public void AddColumn_not_null_without_default_blocks(DatabaseProvider provider)
    {
        var f = Single("""
                    migrationBuilder.AddColumn<int>(
                        name: "Priority",
                        table: "Orders",
                        type: "int",
                        nullable: false);
            """, provider);

        Assert.Equal(LockRisk.Blocks, f.Risk);
    }

    [Fact]
    public void AddColumn_not_null_with_default_is_safe_on_postgres_and_check_on_sql_server()
    {
        const string code = """
                    migrationBuilder.AddColumn<DateTime>(
                        name: "DueDate",
                        table: "Invoices",
                        type: "datetime2",
                        nullable: false,
                        defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));
            """;

        Assert.Empty(Analyze(code, Pg));
        var sql = Single(code);
        Assert.Equal(LockRisk.Check, sql.Risk);
        Assert.Contains("Enterprise", sql.Body);
    }

    [Fact]
    public void AddColumn_with_sql_default_is_check_on_postgres()
    {
        Assert.Equal(LockRisk.Check, Single("""
                    migrationBuilder.AddColumn<Guid>(name: "Token", table: "orders", type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()");
            """, Pg).Risk);
    }

    [Fact]
    public void AddColumn_nullable_is_safe()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.AddColumn<string>(name: "Notes", table: "Orders", type: "nvarchar(max)", nullable: true);
            """));
    }

    // ---------- Others ----------

    [Fact]
    public void AddForeignKey_warns_and_postgres_suggests_not_valid()
    {
        const string code = """
                    migrationBuilder.AddForeignKey(
                        name: "FK_Orders_Customers_CustomerId",
                        table: "Orders",
                        column: "CustomerId",
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
            """;

        Assert.Equal(LockRisk.Warning, Single(code).Risk);
        Assert.Contains("NOT VALID", Single(code, Pg).Fix);
    }

    [Fact]
    public void DropIndex_is_check()
    {
        Assert.Equal(LockRisk.Check, Single("""
                    migrationBuilder.DropIndex(name: "IX_Orders_Status", table: "Orders");
            """).Risk);
    }

    // ---------- Raw SQL ----------

    [Theory]
    [InlineData("""UPDATE Orders SET Status = 'New' WHERE Status IS NULL""", LockRisk.Warning)]
    [InlineData("""DELETE FROM AuditLog WHERE Created < '2020-01-01'""", LockRisk.Warning)]
    [InlineData("""ALTER TABLE Orders ADD CONSTRAINT CK_Qty CHECK (Qty > 0)""", LockRisk.Check)]
    [InlineData("""CREATE INDEX IX_A ON Orders (A)""", LockRisk.Warning)]
    public void Raw_sql_on_sql_server(string sql, LockRisk risk)
    {
        Assert.Equal(risk, Single($"            migrationBuilder.Sql(\"{sql}\");").Risk);
    }

    [Fact]
    public void Raw_create_index_online_on_sql_server_and_concurrently_on_postgres_are_safe()
    {
        Assert.Empty(Analyze("""            migrationBuilder.Sql("CREATE INDEX IX_A ON Orders (A) WITH (ONLINE = ON)");"""));
        Assert.Empty(Analyze("""            migrationBuilder.Sql("CREATE INDEX CONCURRENTLY ix_a ON orders (a)", suppressTransaction: true);""", Pg));
        Assert.Equal(LockRisk.Blocks, Single("""            migrationBuilder.Sql("CREATE UNIQUE INDEX ix_a ON orders (a)");""", Pg).Risk);
    }

    [Theory]
    [InlineData("ALTER TABLE Orders ADD CONSTRAINT FK_X FOREIGN KEY (A) REFERENCES B (Id) ON UPDATE CASCADE")]
    [InlineData("SELECT * FROM Orders FOR UPDATE")]
    [InlineData("UPDATE STATISTICS Orders")]
    [InlineData("-- update the orders later\nSELECT 1")]
    public void Raw_sql_does_not_flag_update_keyword_outside_a_data_change(string sql)
    {
        var findings = Analyze($"            migrationBuilder.Sql(@\"{sql.Replace("\"", "\"\"")}\");");

        Assert.DoesNotContain(findings, f => f.Title == "Raw UPDATE/DELETE");
    }

    [Fact]
    public void Multi_line_verbatim_sql_is_read()
    {
        var f = Single("""
                    migrationBuilder.Sql(@"
                        UPDATE Orders
                        SET Status = 'New'
                        WHERE Status IS NULL;");
            """);

        Assert.Equal(LockRisk.Warning, f.Risk);
    }

    [Fact]
    public void Non_literal_sql_is_check()
    {
        Assert.Equal(LockRisk.Check, Single("""            migrationBuilder.Sql(File.ReadAllText("seed.sql"));""").Risk);
    }

    // ---------- Scope ----------

    [Fact]
    public void Operations_on_a_table_created_earlier_in_up_are_safe()
    {
        Assert.Empty(Analyze("""
                    migrationBuilder.CreateTable(
                        name: "Invoices",
                        columns: table => new
                        {
                            Id = table.Column<int>(type: "int", nullable: false),
                            OrderId = table.Column<int>(type: "int", nullable: false)
                        },
                        constraints: table =>
                        {
                            table.PrimaryKey("PK_Invoices", x => x.Id);
                        });

                    migrationBuilder.CreateIndex(name: "IX_Invoices_OrderId", table: "Invoices", column: "OrderId");
                    migrationBuilder.AddForeignKey(name: "FK_Invoices_Orders", table: "Invoices", column: "OrderId", principalTable: "Orders", principalColumn: "Id");
                    migrationBuilder.AddColumn<int>(name: "Number", table: "Invoices", type: "int", nullable: false);
            """, Pg));
    }

    [Fact]
    public void Index_created_before_its_table_is_not_considered_new()
    {
        var findings = Analyze("""
                    migrationBuilder.CreateIndex(name: "IX_Invoices_OrderId", table: "Invoices", column: "OrderId");
                    migrationBuilder.CreateTable(name: "Invoices", columns: table => new { Id = table.Column<int>(type: "int", nullable: false) });
            """, Pg);

        Assert.Single(findings);
    }

    [Fact]
    public void Same_table_name_in_another_schema_is_not_new()
    {
        Assert.Single(Analyze("""
                    migrationBuilder.CreateTable(name: "Orders", schema: "archive", columns: table => new { Id = table.Column<int>(type: "int", nullable: false) });
                    migrationBuilder.CreateIndex(name: "IX_Orders_Status", table: "Orders", column: "Status");
            """, Pg));
    }

    [Fact]
    public void Only_up_is_analysed()
    {
        Assert.Empty(Analyze(up: "", down: """
                    migrationBuilder.DropTable(name: "Invoices");
            """));
    }

    [Fact]
    public void Line_numbers_point_at_the_call()
    {
        var source = Migration("""
                    migrationBuilder.DropColumn(name: "Fax", table: "Customers");
            """);
        var f = Assert.Single(LockRuleAnalyzer.Analyze(source, Sql));

        Assert.Contains("DropColumn", source.Split('\n')[f.Line - 1]);
    }

    [Fact]
    public void Custom_builder_parameter_name_works()
    {
        var source = """
            class M : Migration
            {
                protected override void Up(MigrationBuilder mb) => mb.DropTable(name: "Old");
            }
            """;

        Assert.Equal(LockRisk.BreaksDeploy, Assert.Single(LockRuleAnalyzer.Analyze(source, Sql)).Risk);
    }
}
