using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgenticLab.Cli.Tools;

public sealed class RepoTools(string repoRoot)
{
    public IList<AITool> AsTools() =>
    [
        AIFunctionFactory.Create(ListFiles, "list_repo_files", "List relative C# file paths inside SampleRepo."),
        AIFunctionFactory.Create(ReadFile, "read_file", "Read UTF-8 text of a file inside SampleRepo by relative path."),
        AIFunctionFactory.Create(FindSymbol, "find_symbol", "Search for a class, record, interface, or method name in SampleRepo.")
    ];

    [Description("List C# files under SampleRepo.")]
    public string ListFiles()
    {
        var sampleRoot = Path.Combine(repoRoot, "SampleRepo");
        if (!Directory.Exists(sampleRoot))
            return "SampleRepo directory not found.";

        var files = Directory.GetFiles(sampleRoot, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(p => Path.GetRelativePath(repoRoot, p).Replace('\\', '/'))
            .OrderBy(p => p);

        return string.Join('\n', files);
    }

    [Description("Read a file safely inside SampleRepo.")]
    public string ReadFile([Description("Relative path under SampleRepo")] string relativePath)
    {
        var fullPath = ResolveSafePath(relativePath);
        if (fullPath is null || !File.Exists(fullPath))
            return $"File not found or outside allowed scope: {relativePath}";

        return File.ReadAllText(fullPath);
    }

    [Description("Find lines containing a symbol name.")]
    public string FindSymbol([Description("Symbol name to search")] string symbol)
    {
        var sampleRoot = Path.Combine(repoRoot, "SampleRepo");
        if (!Directory.Exists(sampleRoot))
            return "SampleRepo directory not found.";

        var matches = new List<string>();
        foreach (var file in Directory.GetFiles(sampleRoot, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(symbol, StringComparison.Ordinal))
                    matches.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
        }

        return matches.Count == 0 ? $"No matches for '{symbol}'." : string.Join('\n', matches);
    }

    private string? ResolveSafePath(string relativePath)
    {
        var sampleRoot = Path.GetFullPath(Path.Combine(repoRoot, "SampleRepo"));
        var candidate = Path.GetFullPath(Path.Combine(repoRoot, relativePath));
        return candidate.StartsWith(sampleRoot, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }
}