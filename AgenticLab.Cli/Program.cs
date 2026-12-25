using System.ClientModel;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using OpenAI;

// ۱. بررسی اجباری وجود AGENTS.md (جلوگیری از Silent Failure)
var agentsMdPath = Path.Combine(Directory.GetCurrentDirectory(), "AGENTS.md");
if (!File.Exists(agentsMdPath))
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"[ERROR] AGENTS.md not found at: {agentsMdPath}. Stopping to prevent blind execution.");
    Console.ResetColor();
    return;
}

var projectRules = await File.ReadAllTextAsync(agentsMdPath);

var repoRoot = Directory.GetCurrentDirectory();
var repoPath = Path.Combine(repoRoot, "SampleRepo");

var csFiles = Directory.GetFiles(repoPath, "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
             && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
    .ToList();

// ۳. ساخت کلاینت و پایپ‌لاین Middleware
var openAiClient = new OpenAIClient(
    new ApiKeyCredential("ollama"),
    new OpenAIClientOptions { Endpoint = new Uri("http://localhost:11434/v1") }
);

var astContext = RoslynCodeIndexer.BuildRepositoryOutline(repoRoot, csFiles);

IChatClient chatClient = openAiClient
    .GetChatClient("qwen2.5-coder:7b")
    .AsIChatClient()
    .AsBuilder()
    .Use(inner => new TelemetryMiddleware(inner))
    .Use(inner => new ContextCompactionMiddleware(inner, keepRecentMessages: 4, compactionThreshold: 6))
    .Build();

// ۴. ساختاردهی پیام‌ها: بخش ثابت (Rules) اول، بخش متغیر (Repo + Task) آخر
var systemPrompt = $"""
    You are a senior .NET software architect.
    Follow these project rules strictly and ONLY reference file paths that exist in <repository_ast_outline>.
    {projectRules}
    Keep Summary as a single plain sentence without extra metadata, ratings, or numbered lists.
    """;

var userPrompt = $"""
    {astContext}

    Task:
    Add an in-memory caching layer for ProductRepository so repeated GetByIdAsync calls don't hit the database.
    """;

var messages = new List<ChatMessage>
{
    new(ChatRole.System, systemPrompt)
};

// نوبت‌های شبیه‌سازی‌شده (با پاسخ‌های کوتاه Assistant تا بدون هدر رفتن وقتِ مدل، تاریخچه پر شود)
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

// الان 8 پیام غیرسیستمی داریم (> 6) -> در فراخوانی بعدی Compaction باید فعال شود
var finalPrompt = $"""
    {astContext}

    Task:
    Add an in-memory caching layer for ProductRepository so repeated GetByIdAsync calls don't hit the database.
    """;

messages.Add(new(ChatRole.User, finalPrompt));

var response = await chatClient.GetResponseAsync<ExecutionPlan>(messages);

if (response.TryGetResult(out var plan))
{
    Console.WriteLine($"Summary: {plan.Summary}");
    Console.WriteLine($"Risk Level: {plan.Risk}\n");

    foreach (var step in plan.Steps.OrderBy(s => s.Order))
    {
        Console.WriteLine($"{step.Order}. [{step.TargetFile}] {step.Action}");
        Console.WriteLine($"   Reason: {step.Reason}");
    }
}
else
{
    Console.WriteLine("Model did not return a valid ExecutionPlan:");
    Console.WriteLine(response.Text);
}

// --- Middleware ---
public class TelemetryMiddleware(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        sw.Stop();

        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"[Middleware] Elapsed: {sw.ElapsedMilliseconds}ms | Input Tokens: {response.Usage?.InputTokenCount} | Output Tokens: {response.Usage?.OutputTokenCount}");
        Console.ResetColor();

        return response;
    }
}

// --- مدل‌های داده ---
public enum RiskLevel { Low, Medium, High }

public record PlanStep(
    [property: Description("Step order starting from 1")] int Order,
    [property: Description("Exact technical action to perform")] string Action,
    [property: Description("Exact relative file path from <repository_ast_outline>")] string TargetFile,
    [property: Description("Engineering reason for this change")] string Reason
);

public record ExecutionPlan(
    string Summary,
    RiskLevel Risk,
    List<PlanStep> Steps
);