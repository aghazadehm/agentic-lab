using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AgenticLab.Cli.Indexing;

public static class RoslynCodeIndexer
{
    public static string BuildRepositoryOutline(string repoRoot, IEnumerable<string> csFiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<repository_ast_outline>");

        foreach (var file in csFiles)
        {
            var relativePath = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            var code = File.ReadAllText(file);
            var root = CSharpSyntaxTree.ParseText(code).GetCompilationUnitRoot();

            sb.AppendLine($"<file path=\"{relativePath}\">");

            foreach (var typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                var header = FormatTypeHeader(typeDecl);
                sb.AppendLine($"  {header}");

                if (typeDecl is not TypeDeclarationSyntax typeWithMembers)
                {
                    continue;
                }

                foreach (var method in typeWithMembers.Members.OfType<MethodDeclarationSyntax>())
                {
                    sb.AppendLine($"    - {FormatMethodSignature(method)}");
                }
            }

            sb.AppendLine("</file>");
        }

        sb.AppendLine("</repository_ast_outline>");
        return sb.ToString();
    }

    private static string FormatTypeHeader(BaseTypeDeclarationSyntax typeDecl)
    {
        var modifiers = FormatModifiers(typeDecl.Modifiers);
        var kind = typeDecl.Kind().ToString().Replace("Declaration", string.Empty, StringComparison.Ordinal);
        var baseList = typeDecl.BaseList is not null
            ? $" : {string.Join(", ", typeDecl.BaseList.Types.Select(t => t.ToString()))}"
            : string.Empty;

        return string.IsNullOrEmpty(modifiers)
            ? $"{kind} {typeDecl.Identifier.Text}{baseList}"
            : $"{modifiers} {kind} {typeDecl.Identifier.Text}{baseList}";
    }

    private static string FormatMethodSignature(MethodDeclarationSyntax method)
    {
        var modifiers = FormatModifiers(method.Modifiers);
        var signature = $"{method.ReturnType} {method.Identifier.Text}{method.ParameterList}";

        return string.IsNullOrEmpty(modifiers)
            ? signature
            : $"{modifiers} {signature}";
    }

    private static string FormatModifiers(SyntaxTokenList modifiers) =>
        string.Join(" ", modifiers.Select(m => m.Text));
}
