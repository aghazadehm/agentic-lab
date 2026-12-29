using System.Text;
using Microsoft.Extensions.AI;

namespace AgenticLab.Cli.Middleware;

public sealed class ContextCompactionChatClient(
    IChatClient innerClient,
    int keepRecentMessages = 4,
    int compactionThreshold = 6)
    : DelegatingChatClient(innerClient)
{
    private const int MaxMessageSnippetLength = 180;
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
            var text = ExtractNormalizedText(msg);

            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var clipped = text.Length > MaxMessageSnippetLength
                ? text[..MaxMessageSnippetLength] + "..."
                : text;
            sb.AppendLine($"- {msg.Role}: {clipped}");
        }

        var result = sb.ToString().Trim();
        return result.Length > MaxSummaryLength ? result[^MaxSummaryLength..] : result;
    }

    private static string ExtractNormalizedText(ChatMessage message)
    {
        var parts = new List<string>();

        foreach (var content in message.Contents)
        {
            switch (content)
            {
                case TextContent textContent when !string.IsNullOrWhiteSpace(textContent.Text):
                    parts.Add(textContent.Text);
                    break;

                case FunctionResultContent resultContent:
                    var rawResult = resultContent.Result switch
                    {
                        null => "null",
                        string str => str,
                        _ => resultContent.Result.ToString() ?? string.Empty
                    };

                    if (!string.IsNullOrWhiteSpace(rawResult))
                    {
                        var snippet = rawResult.Replace("\r", " ").Replace("\n", " ").Trim();
                        if (snippet.Length > MaxMessageSnippetLength)
                        {
                            snippet = snippet[..MaxMessageSnippetLength] + "...";
                        }

                        parts.Add($"[tool_result:{resultContent.CallId}] {snippet}");
                    }
                    break;
            }
        }

        return string.Join(" ", parts)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();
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
