using System.ClientModel;
using AgenticLab.Cli.Contracts;
using AgenticLab.Cli.Indexing;
using AgenticLab.Cli.Middleware;
using Microsoft.Extensions.AI;
using OpenAI;

const string DemoCompactionFlag = "--demo-compaction";
const string DefaultEndpoint = "http://localhost:11434/v1";
const string DefaultModel = "qwen2.5-coder:7b";

var demoCompaction = args.Contains(DemoCompactionFlag, StringComparer.OrdinalIgnoreCase);

// 1. Require AGENTS.md to prevent silent blind execution.
var repoRoot = Directory.GetCurrentDirectory();
var agentsMdPath = Path.Combine(repoRoot, "AGENTS.md");
if (!File.Exists(agentsMdPath))
{
    WriteError($"[ERROR] AGENTS.md not found at: {agentsMdPath}. Stopping to prevent blind execution.");
    return;
}

var projectRules = await File.ReadAllTextAsync(agentsMdPath);

// 2. Index repository C# source files using Roslyn AST parsing.
var repoPath = Path.Combine(repoRoot, "SampleRepo");
var csFiles = Directory.GetFiles(repoPath, "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
             && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
    .ToList();

var astContext = RoslynCodeIndexer.BuildRepositoryOutline(repoRoot, csFiles);

// 3. Build chat client pipeline with telemetry and context compaction middleware.
var openAiClient = new OpenAIClient(
    new ApiKeyCredential("ollama"),
    new OpenAIClientOptions { Endpoint = new Uri(DefaultEndpoint) }
);

IChatClient chatClient = openAiClient
    .GetChatClient(DefaultModel)
    .AsIChatClient()
    .AsBuilder()
    .Use(inner => new TelemetryChatClient(inner))
    .Use(inner => new ContextCompactionChatClient(inner, keepRecentMessages: 4, compactionThreshold: 6))
    .Build();

// 4. Structure messages: static rules first, variable repo outline + task last.
var messages = BuildMessages(projectRules, astContext, demoCompaction);

var response = await chatClient.GetResponseAsync<ExecutionPlan>(messages);

if (response.TryGetResult(out var plan))
{
    PrintPlan(plan);
}
else
{
    Console.WriteLine("Model did not return a valid ExecutionPlan:");
    Console.WriteLine(response.Text);
}

static List<ChatMessage> BuildMessages(string projectRules, string astContext, bool includeScriptedHistory)
{
    var systemPrompt = $"""
        You are a senior .NET software architect.
        Follow these project rules strictly and ONLY reference file paths that exist in <repository_ast_outline>.
        {projectRules}
        Keep Summary as a single plain sentence without extra metadata, ratings, or numbered lists.
        """;

    var messages = new List<ChatMessage>
    {
        new(ChatRole.System, systemPrompt)
    };

    if (includeScriptedHistory)
    {
        AddScriptedCompactionTurns(messages);
    }

    var taskPrompt = $"""
        {astContext}

        Task:
        Add an in-memory caching layer for ProductRepository so repeated GetByIdAsync calls don't hit the database.
        """;

    messages.Add(new(ChatRole.User, taskPrompt));
    return messages;
}

static void AddScriptedCompactionTurns(List<ChatMessage> messages)
{
    // Scripted short turns push non-system message count past compactionThreshold (6)
    // so ContextCompactionChatClient triggers on the next call.
    var scriptedTurns = new (string User, string Assistant)[]
    {
        ("We must use IMemoryCache, not Redis.", "Noted: using IMemoryCache."),
        ("Do NOT modify IProductRepository interface.", "Noted: keep IProductRepository unchanged."),
        ("Cache TTL should be 5 minutes with AbsoluteExpirationRelativeToNow.", "Noted: 5m absolute expiration."),
        ("Avoid background hosted services.", "Noted: no background workers.")
    };

    foreach (var (userMsg, assistantMsg) in scriptedTurns)
    {
        messages.Add(new(ChatRole.User, userMsg));
        messages.Add(new(ChatRole.Assistant, assistantMsg));
    }
}

static void PrintPlan(ExecutionPlan plan)
{
    Console.WriteLine($"Summary: {plan.Summary}");
    Console.WriteLine($"Risk Level: {plan.Risk}\n");

    foreach (var step in plan.Steps.OrderBy(s => s.Order))
    {
        Console.WriteLine($"{step.Order}. [{step.TargetFile}] {step.Action}");
        Console.WriteLine($"   Reason: {step.Reason}");
    }
}

static void WriteError(string message)
{
    var previousColor = Console.ForegroundColor;
    try
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine(message);
    }
    finally
    {
        Console.ForegroundColor = previousColor;
    }
}
