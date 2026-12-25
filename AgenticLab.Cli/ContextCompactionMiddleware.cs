using System.Text;
using Microsoft.Extensions.AI;

public class ContextCompactionMiddleware(
    IChatClient innerClient,
    int keepRecentMessages = 4,
    int compactionThreshold = 6)
    : DelegatingChatClient(innerClient)
{
    private string? _runningSummary;

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var systemMessages = list.Where(m => m.Role == ChatRole.System).ToList();
        var nonSystem = list.Where(m => m.Role != ChatRole.System).ToList();

        if (nonSystem.Count <= compactionThreshold)
        {
            var withExistingSummary = PrependSummary(systemMessages, nonSystem);
            return base.GetResponseAsync(withExistingSummary, options, cancellationToken);
        }

        var toCompact = nonSystem.Take(nonSystem.Count - keepRecentMessages).ToList();
        var recent = nonSystem.TakeLast(keepRecentMessages).ToList();

        _runningSummary = BuildCompactSummary(_runningSummary, toCompact);

        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"[ContextCompaction] Compacted {toCompact.Count} older messages; kept last {keepRecentMessages}.");
        Console.ResetColor();

        var compactedMessages = PrependSummary(systemMessages, recent);
        return base.GetResponseAsync(compactedMessages, options, cancellationToken);
    }

    private IEnumerable<ChatMessage> PrependSummary(
        List<ChatMessage> systemMessages,
        List<ChatMessage> recentMessages)
    {
        if (string.IsNullOrWhiteSpace(_runningSummary))
            return systemMessages.Concat(recentMessages);

        var summaryMessage = new ChatMessage(
            ChatRole.User,
            $"<compacted_history>\n{_runningSummary}\n</compacted_history>");

        return systemMessages.Concat([summaryMessage]).Concat(recentMessages);
    }

    private static string BuildCompactSummary(string? previousSummary, List<ChatMessage> messages)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(previousSummary))
            sb.AppendLine(previousSummary.Trim());

        foreach (var msg in messages)
        {
            var text = string.Join(" ", msg.Contents.OfType<TextContent>().Select(t => t.Text))
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();

            if (string.IsNullOrEmpty(text))
                continue;

            var clipped = text.Length > 180 ? text[..180] + "..." : text;
            sb.AppendLine($"- {msg.Role}: {clipped}");
        }

        // سقف خلاصه تا خودش باعث Context Rot نشود
        var result = sb.ToString().Trim();
        return result.Length > 1200 ? result[^1200..] : result;
    }
}