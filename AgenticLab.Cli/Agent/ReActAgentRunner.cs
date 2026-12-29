using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgenticLab.Cli.Agent;

public sealed class ReActAgentRunner(IChatClient chatClient, int maxIterations = 6)
{
    public async Task<string> RunAsync(
        List<ChatMessage> history,
        IList<AITool> tools,
        CancellationToken cancellationToken = default)
    {
        var options = new ChatOptions
        {
            Tools = tools,
            Temperature = 0.1f
        };

        var seenCalls = new HashSet<string>(StringComparer.Ordinal);
        var availableToolNames = string.Join(", ", tools.OfType<AIFunction>().Select(t => t.Name));

        for (var step = 1; step <= maxIterations; step++)
        {
            var response = await chatClient.GetResponseAsync(history, options, cancellationToken);
            history.AddMessages(response);

            LogContentKinds(step, response);

            var toolCalls = response.Messages
                .SelectMany(m => m.Contents)
                .OfType<FunctionCallContent>()
                .ToList();

            if (toolCalls.Count == 0)
            {
                var fallbackCalls = ExtractTextToolCalls(response.Text);
                if (fallbackCalls.Count > 0)
                {
                    LogFallback(step, fallbackCalls.Count);
                    toolCalls.AddRange(fallbackCalls);
                }
            }

            if (toolCalls.Count == 0)
                return response.Text ?? string.Empty;

            foreach (var call in toolCalls)
            {
                var signature = BuildCallSignature(call);
                object? result;

                if (!seenCalls.Add(signature))
                {
                    result = "Duplicate tool call skipped. You already have this result; summarize your findings and provide the final answer now.";
                    LogSkippedDuplicate(step, call.Name);
                }
                else
                {
                    var tool = tools.OfType<AIFunction>().FirstOrDefault(t => t.Name == call.Name);
                    if (tool is null)
                    {
                        result = $"Error: Unknown tool '{call.Name}'. Available tools: {availableToolNames}";
                    }
                    else
                    {
                        LogToolCall(step, call.Name);

                        var args = call.Arguments is null
                            ? new AIFunctionArguments()
                            : new AIFunctionArguments(call.Arguments);

                        result = await tool.InvokeAsync(args, cancellationToken);
                    }
                }

                var resultContent = new FunctionResultContent(call.CallId, result);
                history.Add(new ChatMessage(ChatRole.Tool, [resultContent]));
            }
        }

        WriteColored(
            ConsoleColor.Yellow,
            $"[MaxIterations] Reached {maxIterations} iterations with tool calls still pending; requesting final summary.");

        history.Add(new ChatMessage(
            ChatRole.User,
            "You have reached the maximum number of tool iterations. Do not call any more tools; provide a concise final summary based strictly on the tool outputs you already gathered."));

        var finalOptions = new ChatOptions { Temperature = 0.1f };
        var finalResponse = await chatClient.GetResponseAsync(history, finalOptions, cancellationToken);
        history.AddMessages(finalResponse);

        return string.IsNullOrWhiteSpace(finalResponse.Text)
            ? "[Stopped] Max ReAct iterations reached without a final answer."
            : finalResponse.Text;
    }

    private static string BuildCallSignature(FunctionCallContent call)
    {
        var serializedArgs = call.Arguments is null
            ? "{}"
            : JsonSerializer.Serialize(call.Arguments);

        return $"{call.Name}:{serializedArgs}";
    }

    private static List<FunctionCallContent> ExtractTextToolCalls(string? text)
    {
        var results = new List<FunctionCallContent>();
        if (string.IsNullOrWhiteSpace(text))
            return results;

        foreach (var jsonObject in ExtractJsonObjects(text))
        {
            if (TryParseToolCallObject(jsonObject, out var call))
                results.Add(call);
        }

        return results;
    }

    private static IEnumerable<string> ExtractJsonObjects(string text)
    {
        var depth = 0;
        var startIndex = -1;
        var inString = false;
        var escaping = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];

            if (escaping)
            {
                escaping = false;
                continue;
            }

            if (ch == '\\' && inString)
            {
                escaping = true;
                continue;
            }

            if (ch == '"')
            {
                inString = !inString;
                continue;
            }

            if (inString)
                continue;

            if (ch == '{')
            {
                if (depth == 0)
                    startIndex = i;
                depth++;
            }
            else if (ch == '}' && depth > 0)
            {
                depth--;
                if (depth == 0 && startIndex >= 0)
                {
                    yield return text[startIndex..(i + 1)];
                    startIndex = -1;
                }
            }
        }
    }

    private static bool TryParseToolCallObject(string json, out FunctionCallContent call)
    {
        call = null!;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (!root.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                return false;

            var name = nameProp.GetString();
            if (string.IsNullOrWhiteSpace(name))
                return false;

            var arguments = new Dictionary<string, object?>();
            if (root.TryGetProperty("arguments", out var argsProp) && argsProp.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in argsProp.EnumerateObject())
                {
                    arguments[prop.Name] = ConvertJsonElement(prop.Value);
                }
            }

            call = new FunctionCallContent(
                callId: $"fallback_{Guid.NewGuid():N}",
                name: name,
                arguments: arguments);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static object? ConvertJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => element.GetRawText()
    };

    private static void LogContentKinds(int step, ChatResponse response)
    {
        var contentKinds = response.Messages
            .SelectMany(m => m.Contents)
            .Select(c => c.GetType().Name)
            .ToArray();

        WriteColored(
            ConsoleColor.DarkGray,
            $"[Step #{step}] Contents: {(contentKinds.Length == 0 ? "none" : string.Join(", ", contentKinds))}");
    }

    private static void LogFallback(int step, int count) =>
        WriteColored(ConsoleColor.DarkYellow, $"[Fallback #{step}] Parsed {count} text JSON tool call(s).");

    private static void LogToolCall(int step, string toolName) =>
        WriteColored(ConsoleColor.Magenta, $"[ToolCall #{step}] {toolName}");

    private static void LogSkippedDuplicate(int step, string toolName) =>
        WriteColored(ConsoleColor.Yellow, $"[Dedupe #{step}] Skipped duplicate call: {toolName}");

    private static void WriteColored(ConsoleColor color, string message)
    {
        var previousColor = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = color;
            Console.WriteLine(message);
        }
        finally
        {
            Console.ForegroundColor = previousColor;
        }
    }
}