using System.ClientModel;
using AgenticLab.Cli.Agent;
using AgenticLab.Cli.Contracts;
using AgenticLab.Cli.Indexing;
using AgenticLab.Cli.Middleware;
using AgenticLab.Cli.Tools;
using Microsoft.Extensions.AI;
using OpenAI;

const string DemoCompactionFlag = "--demo-compaction";
const string ReactFlag = "--react";
const string DefaultEndpoint = "http://localhost:11434/v1";
const string DefaultModel = "qwen2.5-coder:7b";

var demoCompaction = args.Contains(DemoCompactionFlag, StringComparer.OrdinalIgnoreCase);
var useReactAgent = args.Contains(ReactFlag, StringComparer.OrdinalIgnoreCase);

// 1. Require AGENTS.md to prevent silent blind execution.
var repoRoot = Directory.GetCurrentDirectory();
var agentsMdPath = Path.Combine(repoRoot, "AGENTS.md");
if (!File.Exists(agentsMdPath))
{
    WriteError($"[ERROR] AGENTS.md not found at: {agentsMdPath}. Stopping to prevent blind execution.");
    return;
}

var projectRules = await File.ReadAllTextAsync(agentsMdPath);

// 2. Build chat client pipeline with telemetry and context compaction middleware.
var openAiClient = new OpenAIClient(
    new ApiKeyCredential("ollama"),
    new OpenAIClientOptions
    {
        Endpoint = new Uri(DefaultEndpoint),
        NetworkTimeout = TimeSpan.FromMinutes(5)
    }
);

IChatClient chatClient = openAiClient
    .GetChatClient(DefaultModel)
    .AsIChatClient()
    .AsBuilder()
    .Use(inner => new TelemetryChatClient(inner))
    .Use(inner => new ContextCompactionChatClient(inner, keepRecentMessages: 4, compactionThreshold: 6))
    .Build();

// 3. Week 3 mode: ReAct Agent Loop with Tool Calling + Structured ExecutionPlan
if (useReactAgent)
{
    var agentMessages = BuildReactMessages(projectRules, demoCompaction);
    var tools = new RepoTools(repoRoot).AsTools();
    var runner = new ReActAgentRunner(chatClient, maxIterations: 6);

    var finalAnswer = await runner.RunAsync(agentMessages, tools);
    Console.WriteLine(finalAnswer);

    agentMessages.Add(new(
        ChatRole.User,
        """
        Convert your findings above into a valid ExecutionPlan with exact relative file paths.
        Ground every PlanStep in the actual constructor, method signature, and file path observed in the tool outputs.
        Avoid generic steps such as "Open the file" or "Locate the method".
        """));

    var planResponse = await chatClient.GetResponseAsync<ExecutionPlan>(agentMessages);
    if (planResponse.TryGetResult(out var reactPlan))
    {
        Console.WriteLine("\n--- Structured Plan from ReAct ---");
        PrintPlan(reactPlan);
        WarnOnMissingTargetFiles(reactPlan, repoRoot);
    }
    else
    {
        Console.WriteLine("\nModel did not return a valid ExecutionPlan from ReAct findings:");
        Console.WriteLine(planResponse.Text);
    }

    return;
}

// 4. Week 2 mode: Roslyn AST Outline + Structured ExecutionPlan
var repoPath = Path.Combine(repoRoot, "SampleRepo");
var csFiles = Directory.GetFiles(repoPath, "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
             && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
    .ToList();

var astContext = RoslynCodeIndexer.BuildRepositoryOutline(repoRoot, csFiles);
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

static List<ChatMessage> BuildReactMessages(string projectRules, bool includeScriptedHistory)
{
    var systemPrompt = $"""
        You are a senior .NET software architect.
        Follow these project rules strictly:
        {projectRules}

        You have access to tools (list_repo_files, read_file, find_symbol) to inspect SampleRepo.
        Workflow: start with list_repo_files, then call read_file on the relevant target file(s).
        Once you have inspected the relevant file(s), STOP calling discovery or search tools (do not repeat read_file or find_symbol) and immediately provide your final architectural answer grounded in the actual code.
        Do not guess file paths or method signatures.
        """;

    var messages = new List<ChatMessage>
    {
        new(ChatRole.System, systemPrompt)
    };

    if (includeScriptedHistory)
    {
        AddScriptedCompactionTurns(messages);
    }

    var taskPrompt = """
        Task:
        Inspect SampleRepo using your tools and propose a concise plan to add an in-memory caching layer for ProductRepository so repeated GetByIdAsync calls don't hit the database.
        Base your recommendations on the actual types, constructors, and method signatures you read.
        """;

    messages.Add(new(ChatRole.User, taskPrompt));
    return messages;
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

static void WarnOnMissingTargetFiles(ExecutionPlan plan, string repoRoot)
{
    var sampleRoot = Path.Combine(repoRoot, "SampleRepo");

    foreach (var targetFile in plan.Steps.Select(s => s.TargetFile).Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (string.IsNullOrWhiteSpace(targetFile))
        {
            WriteWarning("[WARN] ExecutionPlan contains a step with an empty TargetFile.");
            continue;
        }

        var normalized = targetFile.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var repoCandidate = Path.Combine(repoRoot, normalized);
        var sampleCandidate = Path.Combine(sampleRoot, normalized);

        if (!File.Exists(repoCandidate) && !File.Exists(sampleCandidate))
        {
            WriteWarning($"[WARN] TargetFile does not exist under repository or SampleRepo: {targetFile}");
        }
    }
}

static void WriteWarning(string message)
{
    var previousColor = Console.ForegroundColor;
    try
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine(message);
    }
    finally
    {
        Console.ForegroundColor = previousColor;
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