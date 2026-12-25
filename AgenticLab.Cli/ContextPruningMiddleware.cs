using Microsoft.Extensions.AI;

public class ContextPruningMiddleware(IChatClient innerClient, int maxNonSystemMessages = 6)
    : DelegatingChatClient(innerClient)
{
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var systemMessages = list.Where(m => m.Role == ChatRole.System).ToList();
        var nonSystem = list.Where(m => m.Role != ChatRole.System).ToList();

        if (nonSystem.Count > maxNonSystemMessages)
        {
            var dropped = nonSystem.Count - maxNonSystemMessages;
            nonSystem = nonSystem.TakeLast(maxNonSystemMessages).ToList();

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[ContextPruning] Dropped {dropped} older messages; kept last {maxNonSystemMessages}.");
            Console.ResetColor();
        }

        return base.GetResponseAsync(systemMessages.Concat(nonSystem), options, cancellationToken);
    }
}