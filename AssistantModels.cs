using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

internal sealed record ModelTool(string Name, string Description, JsonElement Parameters)
{
    internal static ModelTool Create(string name, string description, params (string Name, string Type)[] fields) =>
        new(name, description, JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = fields.ToDictionary(field => field.Name, field => new { type = field.Type }),
            required = fields.Select(field => field.Name).ToArray(),
            additionalProperties = false
        }));

    internal void Validate(JsonElement arguments)
    {
        var properties = Parameters.GetProperty("properties");
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Ожидался объект аргументов.");
        foreach (var argument in arguments.EnumerateObject())
            if (!properties.TryGetProperty(argument.Name, out _))
                throw new ArgumentException("Неизвестный аргумент инструмента.");
        foreach (var property in properties.EnumerateObject())
        {
            if (!arguments.TryGetProperty(property.Name, out var value))
                throw new ArgumentException($"Отсутствует аргумент {property.Name}.");
            bool valid = property.Value.GetProperty("type").GetString() switch
            {
                "string" => value.ValueKind == JsonValueKind.String,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                _ => false
            };
            if (!valid)
                throw new ArgumentException($"Неверный формат аргумента {property.Name}.");
        }
    }
}

internal interface IAssistantModel
{
    Task<ChatTurn> NextAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation);
}

internal sealed class AssistantModels(HttpClient http) : IAssistantModel
{
    internal async Task CheckAsync(ModelOptions options, CancellationToken cancellation)
    {
        if (options.Kind == ModelKind.None)
            return;
        if (string.IsNullOrWhiteSpace(options.Model) || (options.Kind == ModelKind.OpenAI && string.IsNullOrWhiteSpace(options.Key)))
            throw new ArgumentException("Укажи название модели и ключ для OpenAI.");
        var probe = ModelTool.Create("connection_probe", "Проверка вызова инструментов.", ("value", "string"));
        var result = await NextAsync(options, "Call connection_probe with value ok.", [new("user", "Run the connection probe using the tool.")],
            [probe], cancellation);
        if (result.Calls?.Any(call => call.Name == probe.Name) != true)
            throw new InvalidOperationException("Модель ответила, но не выполнила проверочный вызов инструмента.");
    }

    public async Task<ChatTurn> NextAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation)
    {
        if (options.Kind == ModelKind.Ollama)
            return await OllamaAsync(options, instructions, turns, tools, cancellation);
        if (options.Kind == ModelKind.OpenAI)
            return await OpenAIAsync(options, instructions, turns, tools, cancellation);
        throw new InvalidOperationException("Подключи OpenAI или Ollama в настройках помощника.");
    }

    private async Task<ChatTurn> OpenAIAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation)
    {
        var input = new List<object>();
        foreach (var turn in turns)
        {
            if (turn.OpenAIItems is { Length: > 0 } items)
                input.AddRange(items.Cast<object>());
            else if (turn.Role == "tool")
                input.Add(new { type = "function_call_output", call_id = turn.CallId, output = turn.Text });
            else if (turn.Calls is { Length: > 0 } priorCalls)
                input.AddRange(priorCalls.Select(call => new { type = "function_call", call_id = call.Id, name = call.Name, arguments = call.Arguments }));
            else
                input.Add(new { role = turn.Role, content = turn.Text });
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Key);
        request.Content = JsonContent.Create(new
        {
            model = options.Model, instructions, input, store = false, parallel_tool_calls = false,
            include = new[] { "reasoning.encrypted_content" },
            tools = tools.Select(tool => new { type = "function", name = tool.Name, description = tool.Description, parameters = tool.Parameters, strict = true })
        });
        using var result = await SendAsync(request, cancellation);
        var itemsOut = result.RootElement.GetProperty("output").EnumerateArray().Select(item => item.Clone()).ToArray();
        var calls = new List<ToolCall>();
        var lines = new List<string>();
        foreach (var item in itemsOut)
        {
            string? type = item.GetProperty("type").GetString();
            if (type == "function_call")
                calls.Add(new(item.GetProperty("call_id").GetString()!, item.GetProperty("name").GetString()!, item.GetProperty("arguments").GetString()!));
            else if (type == "message")
                foreach (var fragment in item.GetProperty("content").EnumerateArray())
                    if (fragment.TryGetProperty("text", out var text) || fragment.TryGetProperty("refusal", out text))
                        lines.Add(text.GetString() ?? "");
        }
        return new("assistant", string.Join("\n", lines), calls.ToArray(), OpenAIItems: itemsOut);
    }

    private async Task<ChatTurn> OllamaAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation)
    {
        var messages = new List<object> { new { role = "system", content = instructions } };
        var callsById = new Dictionary<string, string>();
        foreach (var turn in turns)
        {
            if (turn.Calls is { Length: > 0 } calls)
            {
                foreach (var call in calls)
                    callsById[call.Id] = call.Name;
                messages.Add(new { role = turn.Role, content = turn.Text, tool_calls = calls.Select(call => new
                {
                    function = new { name = call.Name, arguments = JsonSerializer.Deserialize<JsonElement>(call.Arguments) }
                }) });
            }
            else if (turn.Role == "tool")
                messages.Add(new { role = "tool", content = turn.Text, tool_name = callsById.GetValueOrDefault(turn.CallId ?? "") });
            else
                messages.Add(new { role = turn.Role, content = turn.Text });
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:11434/api/chat")
        {
            Content = JsonContent.Create(new
            {
                model = options.Model, messages, stream = false, keep_alive = 0,
                tools = tools.Select(tool => new { type = "function", function = new { name = tool.Name, description = tool.Description, parameters = tool.Parameters } })
            })
        };
        using var result = await SendAsync(request, cancellation);
        var message = result.RootElement.GetProperty("message");
        var requested = new List<ToolCall>();
        if (message.TryGetProperty("tool_calls", out var items))
            foreach (var item in items.EnumerateArray())
            {
                var function = item.GetProperty("function");
                requested.Add(new(Guid.NewGuid().ToString("N"), function.GetProperty("name").GetString()!,
                    function.GetProperty("arguments").GetRawText()));
            }
        return new("assistant", message.GetProperty("content").GetString() ?? "", requested.ToArray());
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        using var response = await http.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Модель вернула HTTP {(int)response.StatusCode}. Проверь модель, ключ и доступность сервиса.");
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation);
    }
}
