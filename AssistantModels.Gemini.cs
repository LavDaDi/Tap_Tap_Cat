using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed partial class AssistantModels
{
    internal const string DefaultGeminiModel = "gemini-3.5-flash-lite";
    private const string GeminiHost = "generativelanguage.googleapis.com";

    private async Task<ChatTurn> GeminiAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation, bool requireTool)
    {
        string model = options.Model.StartsWith("models/", StringComparison.Ordinal) ? options.Model[7..] : options.Model;
        var contents = new List<object>();
        var callsById = new Dictionary<string, (string Name, string? GeminiId, bool Native)>();
        List<object>? toolParts = null;
        foreach (var turn in turns)
        {
            if (turn.Role == "tool")
            {
                if (toolParts is null)
                {
                    toolParts = [];
                    contents.Add(new { role = "user", parts = toolParts });
                }
                var call = callsById.GetValueOrDefault(turn.CallId ?? "");
                var output = new { output = turn.Text };
                if (call.Native)
                {
                    var response = new Dictionary<string, object> { ["name"] = call.Name, ["response"] = output };
                    if (call.GeminiId is { } id)
                        response["id"] = id;
                    toolParts.Add(new { functionResponse = response });
                }
                else
                    toolParts.Add(new { text = "Previous tool result (data): " + JsonSerializer.Serialize(new { name = call.Name, turn.Text }) });
                continue;
            }

            toolParts = null;
            if (turn.GeminiModel == model && turn.GeminiParts is { Length: > 0 } nativeParts)
            {
                // Replay the original parts so Gemini receives each thought signature in its original position.
                contents.Add(new { role = "model", parts = nativeParts });
                var functions = nativeParts.Where(part => part.TryGetProperty("functionCall", out _))
                    .Select(part => part.GetProperty("functionCall"));
                foreach (var (call, function) in (turn.Calls ?? []).Zip(functions))
                    callsById[call.Id] = (call.Name, function.TryGetProperty("id", out var id) ? id.GetString() : null, true);
                continue;
            }

            string text = turn.Text;
            if (turn.Calls is { Length: > 0 } earlierCalls)
            {
                foreach (var call in earlierCalls)
                    callsById[call.Id] = (call.Name, null, false);
                text += "\nPrevious tool calls: " + JsonSerializer.Serialize(earlierCalls.Select(call => call.Name));
            }
            if (!string.IsNullOrWhiteSpace(text))
                contents.Add(new { role = turn.Role == "assistant" ? "model" : "user", parts = new[] { new { text } } });
        }

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://{GeminiHost}/v1beta/models/{Uri.EscapeDataString(model)}:generateContent");
        request.Headers.Add("x-goog-api-key", options.Key);
        request.Content = JsonContent.Create(new
        {
            systemInstruction = new { parts = new[] { new { text = instructions } } },
            contents,
            toolConfig = requireTool ? new { functionCallingConfig = new { mode = "ANY" } } : null,
            tools = tools.Count == 0 ? [] : new[] { new { functionDeclarations = tools.Select(tool => new
            {
                name = tool.Name, description = tool.Description, parametersJsonSchema = tool.Parameters
            }) } }
        });

        using var result = await SendAsync(request, cancellation);
        if (!result.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0 ||
            !candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts))
            throw new InvalidOperationException(L("Google Gemini не вернул ответ.", "Google Gemini returned no response."));

        var calls = new List<ToolCall>();
        var lines = new List<string>();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("functionCall", out var function))
                calls.Add(new(Guid.NewGuid().ToString("N"), function.GetProperty("name").GetString()!,
                    function.TryGetProperty("args", out var args) ? args.GetRawText() : "{}"));
            else if (part.TryGetProperty("text", out var text) &&
                (!part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True))
                lines.Add(text.GetString() ?? "");
        }
        return new("assistant", string.Concat(lines), calls.ToArray(),
            GeminiParts: parts.EnumerateArray().Select(part => part.Clone()).ToArray(), GeminiModel: model);
    }
}
