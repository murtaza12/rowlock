using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RowLock.Core.History;

namespace RowLock.Core.LockRules;

/// <summary>Ordered from most to least severe.</summary>
public enum LockRisk
{
    Blocks,
    BreaksDeploy,
    Warning,
    Check,
}

/// <param name="Line">1-based line of the call in the migration file.</param>
public sealed record LockFinding(LockRisk Risk, string Operation, string Table, int Line, string Title, string Body, string Fix);

/// <summary>
/// Looks at the <c>migrationBuilder</c> calls in a migration's <c>Up()</c> (Roslyn syntax, no build) and flags
/// operations that lock tables or break a rolling deploy. Generated-code facts relied on (EF Core
/// CSharpMigrationOperationGenerator): <c>nullable:</c> is always written; <c>oldNullable: true</c> only when true;
/// <c>oldClrType: typeof(T)</c>; IsCreatedOnline() â†’ <c>.Annotation("SqlServer:Online", true)</c>;
/// IsCreatedConcurrently() â†’ <c>.Annotation("Npgsql:CreatedConcurrently", true)</c>.
/// </summary>
public static partial class LockRuleAnalyzer
{
    public static IReadOnlyList<LockFinding> Analyze(string sourceText, DatabaseProvider provider)
    {
        var root = CSharpSyntaxTree.ParseText(sourceText).GetCompilationUnitRoot();
        var up = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Identifier.ValueText == "Up" && m.ParameterList.Parameters.Count == 1);
        if (up?.Body is null && up?.ExpressionBody is null)
        {
            return [];
        }

        var builder = up!.ParameterList.Parameters[0].Identifier.ValueText;
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var findings = new List<LockFinding>();

        var calls = up.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => i.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax id } && id.Identifier.ValueText == builder)
            .OrderBy(i => i.SpanStart);

        foreach (var call in calls)
        {
            var member = (MemberAccessExpressionSyntax)call.Expression;
            var op = new Op(call, member.Name, provider);

            if (op.Method == "CreateTable")
            {
                if (op.String("name", 0) is { } t)
                {
                    created.Add(op.QualifiedTable(t));
                }

                continue;
            }

            // Anything on a table created earlier in this Up() is safe: new table, no rows yet.
            var table = op.Method is "DropTable" or "RenameTable" ? op.String("name", 0) : op.String("table", 1);
            if (table is not null && created.Contains(op.QualifiedTable(table)))
            {
                continue;
            }

            var finding = op.Method switch
            {
                "AlterColumn" => AlterColumn(op, table),
                "CreateIndex" => CreateIndex(op, table),
                "DropColumn" => Breaks(op, table, $"Dropping column {op.String("name", 0)} from {table}",
                    $"During a rolling deploy, instances still running the old code read or write {op.String("name", 0)} and fail.",
                    "Stop using the column in one release, then drop it in the next."),
                "DropTable" => Breaks(op, table, $"Dropping table {table}",
                    $"During a rolling deploy, instances still running the old code use {table} and fail.",
                    "Stop using the table in one release, then drop it in the next."),
                "RenameColumn" => Breaks(op, table, $"Renaming {table}.{op.String("name", 0)} to {op.String("newName", 2)}",
                    "During a rolling deploy, instances still running the old code use the old name and fail.",
                    "Add the new column, write to both, switch reads, then drop the old one in a later release."),
                "RenameTable" => Breaks(op, table, $"Renaming table {table} to {op.String("newName", -1)}",
                    "During a rolling deploy, instances still running the old code use the old name and fail.",
                    "Rename in a release after no running code uses the old name, or use a view with the old name in between."),
                "AddColumn" => AddColumn(op, table),
                "AddForeignKey" => Finding(op, LockRisk.Warning, table, $"Adding foreign key {op.String("name", 0)} on {table}",
                    $"Adding a foreign key checks every existing row in {table} and blocks writes to both tables while it does.",
                    provider == DatabaseProvider.Postgres
                        ? "On a large table, add it with NOT VALID and run VALIDATE CONSTRAINT separately (raw SQL); validation then doesn't block writes."
                        : "On a large table, run this migration in a quiet period."),
                "DropIndex" => Finding(op, LockRisk.Check, table ?? "?", $"Dropping index {op.String("name", 0)}",
                    "Queries that used this index may get slower once it's gone.",
                    "Check the queries that use it before dropping it."),
                "Sql" => RawSql(op),
                _ => null,
            };

            if (finding is not null)
            {
                findings.Add(finding);
            }
        }

        return findings;
    }

    private static LockFinding? AlterColumn(Op op, string? table)
    {
        var column = op.String("name", 0);
        var where = $"{table}.{column}";
        var newClr = op.GenericType;
        var oldClr = op.TypeOf("oldClrType");
        var nullable = op.Bool("nullable") ?? false;
        var oldNullable = op.Bool("oldNullable") ?? false;
        var newType = op.String("type", -1);
        var oldType = op.String("oldType", -1);

        if (newClr is null || oldClr is null)
        {
            return Unclear(op, table, where);
        }

        if (NormaliseClr(newClr) != NormaliseClr(oldClr))
        {
            return Finding(op, LockRisk.Blocks, table, $"Changing {where} from {oldClr} to {newClr}",
                $"Changing a column's type rewrites {table} while holding a lock that blocks reads and writes.",
                "Add a new column, backfill it in batches, switch the code over, then drop the old column in a later release.");
        }

        var results = new List<LockFinding>();
        var sameStoreType = string.Equals(newType, oldType, StringComparison.OrdinalIgnoreCase) && op.Int("maxLength") == op.Int("oldMaxLength");

        if (!sameStoreType)
        {
            if (NormaliseClr(newClr) == "string" && StringLength(op, newType, "maxLength") is { } newLen && StringLength(op, oldType, "oldMaxLength") is { } oldLen
                && BaseType(newType, op.Provider) == BaseType(oldType, op.Provider))
            {
                if (newLen < oldLen)
                {
                    var lengthFn = op.Provider == DatabaseProvider.Postgres ? "length" : "LEN";
                    results.Add(Finding(op, LockRisk.Warning, table, $"Shortening {where} from {Describe(oldLen)} to {Describe(newLen)}",
                        $"Shortening a column checks every row of {table} under lock and fails if any value is longer.",
                        $"Check first: SELECT MAX({lengthFn}({column})) FROM {table}."));
                }

                // Widening a string is safe.
            }
            else
            {
                return Unclear(op, table, where);
            }
        }

        if (oldNullable && !nullable)
        {
            var pgTip = op.Provider == DatabaseProvider.Postgres
                ? " On PostgreSQL 12+, adding a CHECK (... IS NOT NULL) NOT VALID constraint and validating it first lets SET NOT NULL skip the scan."
                : string.Empty;
            // Verified with dotnet ef migrations script (EF Core 10, SqlServer and Npgsql): with a default, EF emits
            // "UPDATE … SET col = default WHERE col IS NULL" before setting NOT NULL.
            var body = op.Has("defaultValue") || op.Has("defaultValueSql")
                ? $"EF Core first sets existing NULLs to the default with one UPDATE over {table}, then makes the column NOT NULL, which scans every row. Both hold locks on {table} while they run."
                : $"Making a column NOT NULL scans every row of {table} under lock and fails if any row is NULL.";
            results.Add(Finding(op, LockRisk.Warning, table, $"Making {where} NOT NULL", body,
                "On a large table, backfill the NULLs in batches before this migration runs." + pgTip));
        }

        if (results.Count == 0 && sameStoreType && oldNullable == nullable)
        {
            // Same type, same nullability: something else changed (default, collation, â€¦).
            return Unclear(op, table, where);
        }

        return results.OrderBy(r => r.Risk).FirstOrDefault() is { } worst
            ? worst with { Body = string.Join(" ", results.OrderBy(r => r.Risk).Select(r => r.Body)) }
            : null;
    }

    private static LockFinding Unclear(Op op, string? table, string where) =>
        Finding(op, LockRisk.Check, table ?? "?", $"Altering {where}",
            "RowLock can't tell from the migration whether this change rewrites the table.",
            "Look at the SQL it generates with dotnet ef migrations script.");

    private static LockFinding? CreateIndex(Op op, string? table)
    {
        var unique = op.Bool("unique") ?? false;
        var name = op.String("name", 0);
        var duplicates = unique ? " It is unique, so it also fails if existing rows have duplicate values; check for them first." : string.Empty;

        if (op.Provider == DatabaseProvider.Postgres)
        {
            if (op.HasAnnotation("Npgsql:CreatedConcurrently"))
            {
                return unique ? Finding(op, LockRisk.Warning, table, $"Creating unique index {name} on {table}", duplicates.Trim(), "Check for duplicates before deploying.") : null;
            }

            return Finding(op, LockRisk.Blocks, table, $"Creating index {name} on {table}",
                $"CREATE INDEX blocks writes to {table} until the index is built.{duplicates}",
                "Use .IsCreatedConcurrently() on the index so it is built without blocking writes.");
        }

        if (op.HasAnnotation("SqlServer:Online"))
        {
            return unique ? Finding(op, LockRisk.Warning, table, $"Creating unique index {name} on {table}", duplicates.Trim(), "Check for duplicates before deploying.") : null;
        }

        return Finding(op, LockRisk.Warning, table, $"Creating index {name} on {table}",
            $"Building an index offline blocks writes to {table} until it finishes.{duplicates}",
            "Use .IsCreatedOnline() on the index to build it online (Enterprise edition and Azure SQL).");
    }

    private static LockFinding? AddColumn(Op op, string? table)
    {
        var nullable = op.Bool("nullable") ?? false;
        if (nullable)
        {
            return null;
        }

        var column = op.String("name", 0);
        var hasDefault = op.Has("defaultValue");
        var hasDefaultSql = op.Has("defaultValueSql");
        var computed = op.Has("computedColumnSql");

        if (!hasDefault && !hasDefaultSql && !computed)
        {
            return Finding(op, LockRisk.Blocks, table, $"Adding NOT NULL column {table}.{column} without a default",
                $"Adding a NOT NULL column with no default fails if {table} already has rows.",
                "Give it a default, or add it as nullable, backfill it, then make it NOT NULL.");
        }

        if (op.Provider == DatabaseProvider.Postgres)
        {
            return hasDefaultSql || computed
                ? Finding(op, LockRisk.Check, table, $"Adding {table}.{column} with a SQL default",
                    "On PostgreSQL 11+ a constant default is instant, but a volatile default (e.g. random()) or a stored computed column rewrites the table.",
                    "Make sure the default is not volatile, or add the column nullable and backfill it.")
                : null; // Constant default on PostgreSQL 11+: metadata-only.
        }

        return Finding(op, LockRisk.Check, table, $"Adding NOT NULL column {table}.{column} with a default",
            "On SQL Server Enterprise edition and Azure SQL this is a metadata-only change; on Standard edition it updates every row under lock.",
            "Check your edition. On Standard, add the column nullable, backfill in batches, then make it NOT NULL.");
    }

    private static LockFinding? RawSql(Op op)
    {
        var sql = op.String("sql", 0);
        if (sql is null)
        {
            return Finding(op, LockRisk.Check, "?", "Raw SQL",
                "RowLock couldn't read this SQL (it isn't a plain string literal).",
                "Review what it does to large tables.");
        }

        var text = SqlComments().Replace(sql, " ");
        if (CreateIndexSql().IsMatch(text))
        {
            if (op.Provider == DatabaseProvider.Postgres && !text.Contains("CONCURRENTLY", StringComparison.OrdinalIgnoreCase))
            {
                return Finding(op, LockRisk.Blocks, "?", "Raw CREATE INDEX",
                    "CREATE INDEX without CONCURRENTLY blocks writes to the table until the index is built.",
                    "Use CREATE INDEX CONCURRENTLY (it can't run inside a transaction: pass suppressTransaction: true to Sql()).");
            }

            if (op.Provider == DatabaseProvider.SqlServer && !OnlineOn().IsMatch(text))
            {
                return Finding(op, LockRisk.Warning, "?", "Raw CREATE INDEX",
                    "Building an index offline blocks writes to the table until it finishes.",
                    "Add WITH (ONLINE = ON) (Enterprise edition and Azure SQL).");
            }
        }

        if (DataChangeSql().IsMatch(text))
        {
            return Finding(op, LockRisk.Warning, "?", "Raw UPDATE/DELETE",
                "A data change in a migration runs in one transaction and locks every row it touches until it finishes.",
                "For large tables, update in batches or run it outside the migration.");
        }

        if (AlterTableSql().IsMatch(text))
        {
            return Finding(op, LockRisk.Check, "?", "Raw ALTER TABLE",
                "RowLock can't tell how this ALTER TABLE locks the table.",
                "Check what it does on a table the size of production's.");
        }

        return null;
    }

    private static LockFinding Breaks(Op op, string? table, string title, string body, string fix) =>
        Finding(op, LockRisk.BreaksDeploy, table ?? "?", title, body, fix);

    private static LockFinding Finding(Op op, LockRisk risk, string? table, string title, string body, string fix) =>
        new(risk, op.Method, table ?? "?", op.Line, title, body, fix);

    private static int? StringLength(Op op, string? storeType, string maxLengthArg)
    {
        if (op.Int(maxLengthArg) is { } n)
        {
            return n;
        }

        if (storeType is null)
        {
            return null;
        }

        if (storeType.Contains("(max)", StringComparison.OrdinalIgnoreCase)
            || (op.Provider == DatabaseProvider.Postgres && (storeType.Equals("text", StringComparison.OrdinalIgnoreCase) || storeType.Equals("character varying", StringComparison.OrdinalIgnoreCase))))
        {
            return int.MaxValue;
        }

        var m = LengthInType().Match(storeType);
        return m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // On PostgreSQL varchar(n) â†’ text is binary-coercible (no rewrite), so treat them as one family.
    private static string? BaseType(string? storeType, DatabaseProvider provider) => storeType is null ? null
        : provider == DatabaseProvider.Postgres && storeType.Equals("text", StringComparison.OrdinalIgnoreCase) ? "character varying"
        : storeType.Split('(')[0].Trim().ToLowerInvariant();

    private static string Describe(int length) => length == int.MaxValue ? "unlimited" : $"{length} characters";

    private static string NormaliseClr(string type)
    {
        var t = type.Replace("global::", string.Empty, StringComparison.Ordinal).Replace("System.", string.Empty, StringComparison.Ordinal).Trim();
        if (t.EndsWith('?'))
        {
            t = t[..^1];
        }

        if (t.StartsWith("Nullable<", StringComparison.Ordinal))
        {
            t = t["Nullable<".Length..^1];
        }

        return t switch
        {
            "String" => "string", "Int32" => "int", "Int64" => "long", "Int16" => "short", "Byte" => "byte",
            "Boolean" => "bool", "Decimal" => "decimal", "Double" => "double", "Single" => "float", "Char" => "char",
            "Byte[]" => "byte[]",
            _ => t,
        };
    }

    /// <summary>Reads the arguments of one migrationBuilder call, by name or (for the first few) by position.</summary>
    private sealed class Op(InvocationExpressionSyntax call, SimpleNameSyntax name, DatabaseProvider provider)
    {
        public string Method { get; } = name.Identifier.ValueText;

        public DatabaseProvider Provider { get; } = provider;

        public int Line { get; } = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        public string? GenericType { get; } = name is GenericNameSyntax g && g.TypeArgumentList.Arguments.Count == 1 ? g.TypeArgumentList.Arguments[0].ToString() : null;

        public bool Has(string argName) => Named(argName) is { } e && e is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression };

        public string? String(string argName, int position) =>
            (Named(argName) ?? Positional(position)) is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } s ? s.Token.ValueText : null;

        public bool? Bool(string argName) => Named(argName) switch
        {
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.TrueLiteralExpression } => true,
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.FalseLiteralExpression } => false,
            _ => null,
        };

        public int? Int(string argName) =>
            Named(argName) is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NumericLiteralExpression } n && n.Token.Value is int i ? i : null;

        public string? TypeOf(string argName) => Named(argName) is TypeOfExpressionSyntax t ? t.Type.ToString() : null;

        public string QualifiedTable(string table) => (String("schema", -1) is { } s ? s + "." : string.Empty) + table;

        /// <summary>True if the call is followed by <c>.Annotation("name", true)</c> in the same expression chain.</summary>
        public bool HasAnnotation(string annotation)
        {
            SyntaxNode node = call;
            while (node.Parent is MemberAccessExpressionSyntax ma && ma.Parent is InvocationExpressionSyntax next)
            {
                if (ma.Name.Identifier.ValueText == "Annotation"
                    && next.ArgumentList.Arguments.Count == 2
                    && next.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } key
                    && key.Token.ValueText == annotation
                    && next.ArgumentList.Arguments[1].Expression.IsKind(SyntaxKind.TrueLiteralExpression))
                {
                    return true;
                }

                node = next;
            }

            return false;
        }

        private ExpressionSyntax? Named(string argName) =>
            call.ArgumentList.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == argName)?.Expression;

        private ExpressionSyntax? Positional(int position)
        {
            if (position < 0)
            {
                return null;
            }

            var positional = call.ArgumentList.Arguments.TakeWhile(a => a.NameColon is null).ToList();
            return position < positional.Count ? positional[position].Expression : null;
        }
    }

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex SqlComments();

    [GeneratedRegex(@"\bCREATE\s+(UNIQUE\s+)?((NON)?CLUSTERED\s+)?INDEX\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateIndexSql();

    [GeneratedRegex(@"\bONLINE\s*=\s*ON\b", RegexOptions.IgnoreCase)]
    private static partial Regex OnlineOn();

    // Statement-initial only, so "ON UPDATE CASCADE" or "FOR UPDATE" don't count; UPDATE STATISTICS isn't a data change.
    [GeneratedRegex(@"(?:^|;)\s*(?:UPDATE(?!\s+STATISTICS\b)|DELETE)\s", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex DataChangeSql();

    [GeneratedRegex(@"\bALTER\s+TABLE\b", RegexOptions.IgnoreCase)]
    private static partial Regex AlterTableSql();

    [GeneratedRegex(@"\((\d+)\)")]
    private static partial Regex LengthInType();
}
