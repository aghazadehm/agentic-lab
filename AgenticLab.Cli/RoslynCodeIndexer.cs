using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
                var modifiers = string.Join(" ", typeDecl.Modifiers.Select(m => m.Text));
                var kind = typeDecl.Kind().ToString().Replace("Declaration", "");
                var name = typeDecl switch
                {
                    TypeDeclarationSyntax tds => tds.Identifier.Text,
                    _ => typeDecl.Identifier.Text
                };

                var baseList = typeDecl.BaseList is not null
                    ? $" : {string.Join(", ", typeDecl.BaseList.Types.Select(t => t.ToString()))}"
                    : string.Empty;

                sb.AppendLine($"  {modifiers} {kind} {name}{baseList}".Trim());

                if (typeDecl is TypeDeclarationSyntax typeWithMembers)
                {
                    foreach (var method in typeWithMembers.Members.OfType<MethodDeclarationSyntax>())
                    {
                        var mMod = string.Join(" ", method.Modifiers.Select(m => m.Text));
                        sb.AppendLine($"    - {mMod} {method.ReturnType} {method.Identifier.Text}{method.ParameterList}".Trim());
                    }
                }
            }

            sb.AppendLine("</file>");
        }

        sb.AppendLine("</repository_ast_outline>");
        return sb.ToString();
    }
}