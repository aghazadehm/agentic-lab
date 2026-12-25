using System.Text;
using Microsoft.Extensions.AI;

namespace AgenticLab.Cli.Middleware;

public sealed class ContextCompactionChatClient(
    IChatClient innerClient,
    int keepRecentMessages = 4,
    int compactionThreshold = 6)
    : DelegatingChatClient(innerClient)
{
    private const int MaxMessageExcerptLength = 180;
    private const int MaxSummaryLength = 1200;

    private string? _runningSummary;

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var preparedMessages = CompactIfNeeded(messages);
        return base.GetResponseAsync(preparedMessages, options, cancellationToken);
    }

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var preparedMessages = CompactIfNeeded(messages);
        return base.GetStreamingResponseAsync(preparedMessages, options, cancellationToken);
    }

    private IEnumerable<ChatMessage> CompactIfNeeded(IEnumerable<ChatMessage> messages)
    {
        var list = messages.ToList();
        var systemMessages = list.Where(m => m.Role == ChatRole.System).ToList();
        var nonSystem = list.Where(m => m.Role != ChatRole.System).ToList();

        if (nonSystem.Count <= compactionThreshold)
        {
            return string.IsNullOrWhiteSpace(_runningSummary)
                ? systemMessages.Concat(nonSystem)
                : PrependSummary(systemMessages, nonSystem, _runningSummary);
        }

        var toCompact = nonSystem.Take(nonSystem.Count - keepRecentMessages).ToList();
        var recent = nonSystem.TakeLast(keepRecentMessages).ToList();

        _runningSummary = BuildCompactSummary(_runningSummary, toCompact);
        WriteCompactionNotice(toCompact.Count, keepRecentMessages);

        return string.IsNullOrWhiteSpace(_runningSummary)
            ? systemMessages.Concat(recent)
            : PrependSummary(systemMessages, recent, _runningSummary);
    }

    private static IEnumerable<ChatMessage> PrependSummary(
        List<ChatMessage> systemMessages,
        List<ChatMessage> recentMessages,
        string summary)
    {
        var summaryMessage = new ChatMessage(
            ChatRole.User,
            $"<compacted_history>\n{summary}\n</compacted_history>");

        return systemMessages.Concat([summaryMessage]).Concat(recentMessages);
    }

    private static string BuildCompactSummary(string? previousSummary, List<ChatMessage> messages)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(previousSummary))
        {
            sb.AppendLine(previousSummary.Trim());
        }

        foreach (var msg in messages)
        {
            var text = string.Join(" ", msg.Contents.OfType<TextContent>().Select(t => t.Text))
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();

            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var clipped = text.Length > MaxMessageExcerptLength
                ? text[..MaxMessageExcerptLength] + "..."
                : text;
            sb.AppendLine($"- {msg.Role}: {clipped}");
        }

        var result = sb.ToString().Trim();
        return result.Length > MaxSummaryLength ? result[^MaxSummaryLength..] : result;
    }

    private static void WriteCompactionNotice(int compactedCount, int keptCount)
    {
        var previousColor = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[ContextCompaction] Compacted {compactedCount} older messages; kept last {keptCount}.");
        }
        finally
        {
            Console.ForegroundColor = previousColor;
        }
    }
}
