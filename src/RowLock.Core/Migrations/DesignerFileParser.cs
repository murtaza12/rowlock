using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RowLock.Core.Migrations;

/// <summary>
/// Reads <c>[Migration("…")]</c> and <c>[DbContext(typeof(…))]</c> from a migration's Designer file
/// using Roslyn syntax parsing (no build, no semantic model).
/// </summary>
public static class DesignerFileParser
{
    public static (IReadOnlyList<CodeMigration> Migrations, IReadOnlyList<DiscoveryWarning> Warnings) Parse(string sourceText, string filePath)
    {
        var root = CSharpSyntaxTree.ParseText(sourceText, path: filePath).GetCompilationUnitRoot();
        var migrations = new List<CodeMigration>();
        var warnings = new List<DiscoveryWarning>();

        foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            var attributes = cls.AttributeLists.SelectMany(l => l.Attributes).ToList();
            var migrationAttr = attributes.FirstOrDefault(a => SimpleName(a.Name) == "Migration");
            if (migrationAttr is null)
            {
                continue; // Not a migration (e.g. a model snapshot or a resources Designer file).
            }

            var where = $"class {cls.Identifier.ValueText}";

            if (FirstArgument(migrationAttr) is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } idLiteral
                || string.IsNullOrWhiteSpace(idLiteral.Token.ValueText))
            {
                warnings.Add(new DiscoveryWarning(filePath,
                    $"{where}: [Migration] does not have a plain string ID, so RowLock skipped it. EF Core generates a string literal here; restore it."));
                continue;
            }

            var id = idLiteral.Token.ValueText;
            var contextAttr = attributes.FirstOrDefault(a => SimpleName(a.Name) == "DbContext");
            if (contextAttr is null || FirstArgument(contextAttr) is not TypeOfExpressionSyntax typeOf)
            {
                warnings.Add(new DiscoveryWarning(filePath,
                    $"{where}: migration {id} has no [DbContext(typeof(...))] attribute. EF Core ignores migrations without it, so RowLock skipped it too."));
                continue;
            }

            var written = typeOf.Type.ToString().Replace("global::", string.Empty, StringComparison.Ordinal);
            var simple = written[(written.LastIndexOf('.') + 1)..];
            migrations.Add(new CodeMigration(id, simple, written, filePath));
        }

        return (migrations, warnings);
    }

    /// <summary>DbContext names of model snapshot classes (<c>[DbContext(typeof(X))] class … : ModelSnapshot</c>) in a file.</summary>
    public static IReadOnlyList<string> ParseSnapshotContexts(string sourceText)
    {
        var root = CSharpSyntaxTree.ParseText(sourceText).GetCompilationUnitRoot();
        return root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(c => c.BaseList?.Types.Any(t => t.Type is NameSyntax n && SimpleName(n) == "ModelSnapshot") == true)
            .Select(c => c.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => SimpleName(a.Name) == "DbContext"))
            .Select(a => a is null ? null : FirstArgument(a) as TypeOfExpressionSyntax)
            .OfType<TypeOfExpressionSyntax>()
            .Select(t =>
            {
                var written = t.Type.ToString().Replace("global::", string.Empty, StringComparison.Ordinal);
                return written[(written.LastIndexOf('.') + 1)..];
            })
            .ToList();
    }

    private static ExpressionSyntax? FirstArgument(AttributeSyntax attribute) =>
        attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null && a.NameColon is null)?.Expression;

    private static string SimpleName(NameSyntax name)
    {
        var text = name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
            SimpleNameSyntax s => s.Identifier.ValueText,
            _ => name.ToString(),
        };

        return text.EndsWith("Attribute", StringComparison.Ordinal) ? text[..^"Attribute".Length] : text;
    }
}
