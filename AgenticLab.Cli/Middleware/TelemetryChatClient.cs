using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgenticLab.Cli.Middleware;

public sealed class TelemetryChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        sw.Stop();

        WriteTelemetry(sw.ElapsedMilliseconds, response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        long? inputTokens = null;
        long? outputTokens = null;

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            foreach (var usageContent in update.Contents.OfType<UsageContent>())
            {
                inputTokens ??= usageContent.Details.InputTokenCount;
                outputTokens = usageContent.Details.OutputTokenCount ?? outputTokens;
            }

            yield return update;
        }

        sw.Stop();
        WriteTelemetry(sw.ElapsedMilliseconds, inputTokens, outputTokens);
    }

    private static void WriteTelemetry(long elapsedMs, long? inputTokens, long? outputTokens)
    {
        var previousColor = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[Telemetry] Elapsed: {elapsedMs}ms | Input Tokens: {inputTokens} | Output Tokens: {outputTokens}");
        }
        finally
        {
            Console.ForegroundColor = previousColor;
        }
    }
}
