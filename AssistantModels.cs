using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record ModelTool(string Name, string Description, JsonElement Parameters)
{
    internal static ModelTool Create(string name, string description, params (string Name, string Type)[] fields) =>
        new(name, description, JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = fields.ToDictionary(field => field.Name, field => field.Type == "string[]"
                ? (object)new { type = "array", items = new { type = "string" } }
                : new { type = field.Type }),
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
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                "array" => value.ValueKind == JsonValueKind.Array &&
                    value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String),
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

internal sealed partial class AssistantModels(HttpClient http, Func<ulong>? availableMemory = null) : IAssistantModel
{
    internal const string DefaultOpenAIModel = "gpt-5-mini";
    internal static string? CloudName(ModelKind kind) => kind switch
    {
        ModelKind.OpenAI => "OpenAI",
        ModelKind.Gemini => "Google Gemini",
        _ => null
    };
    internal OllamaLocal Local { get; } = new(http, availableMemory);
    internal bool IsPaused { get; set; }
    private readonly SemaphoreSlim localWork = new(1, 1);

    internal async Task DownloadLocalAsync(LocalModel model, IProgress<ModelDownloadProgress> progress, CancellationToken cancellation)
    {
        await localWork.WaitAsync(cancellation);
        try
        {
            RequireRunning();
            await Local.DownloadAsync(model, progress, cancellation);
        }
        finally { localWork.Release(); }
    }

    private void RequireRunning()
    {
        if (IsPaused)
            throw new InvalidOperationException(L("Помощник на паузе. Возобнови его через меню в трее.",
                "The assistant is paused. Resume it from the tray menu."));
    }

    internal async Task CheckAsync(ModelOptions options, CancellationToken cancellation)
    {
        if (options.Kind == ModelKind.None)
            return;
        if (string.IsNullOrWhiteSpace(options.Model))
            throw new ArgumentException(L("Укажи название модели.", "Enter a model name."));
        if (CloudName(options.Kind) is { } provider && string.IsNullOrWhiteSpace(options.Key))
            throw new ArgumentException(L($"Укажи API-ключ {provider}.", $"Enter a {provider} API key."));
        var probe = ModelTool.Create("connection_probe", "Проверка вызова инструментов.", ("value", "string"));
        var result = await NextAsync(options, "Call connection_probe with value ok.", [new("user", "Run the connection probe using the tool.")],
            [probe], cancellation);
        var call = result.Calls?.FirstOrDefault(call => call.Name == probe.Name);
        if (call is null)
            throw new InvalidOperationException("Модель ответила, но не выполнила проверочный вызов инструмента.");
        using var args = JsonDocument.Parse(call.Arguments);
        probe.Validate(args.RootElement);
    }

    public Task<ChatTurn> NextAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation) =>
        NextAsync(options, instructions, turns, tools, cancellation, requireTool: false);

    internal async Task<ChatTurn> NextAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation, bool requireTool)
    {
        RequireRunning();
        if (options.Kind == ModelKind.Ollama)
        {
            await localWork.WaitAsync(cancellation);
            try
            {
                RequireRunning();
                var installed = await Local.FindAsync(cancellation) ?? throw new InvalidOperationException(
                    L("Ollama недоступна. Запусти её или открой мастер в «Подключениях».", "Ollama is unavailable. Start it or open the setup wizard."));
                var model = OllamaLocal.FindModel(installed, options.Model) ?? throw new InvalidOperationException(
                    L("Локальная модель не найдена. Открой мастер в «Подключениях».", "Local model missing. Open the setup wizard."));
                Local.RequireMemory(model);
                if (!await Local.SupportsToolsAsync(model.Name, cancellation))
                    throw new InvalidOperationException(L("Выбери в мастере локальную модель с поддержкой действий.",
                        "Use the setup wizard to select a local model that supports actions."));
                try { return await OllamaAsync(options with { Model = model.Name }, instructions, turns, tools, cancellation); }
                catch (Exception error) when (error is OperationCanceledException or HttpRequestException)
                {
                    await Local.ReleaseAsync(model.Name);
                    throw;
                }
            }
            finally { localWork.Release(); }
        }
        if (options.Kind == ModelKind.OpenAI)
            return await OpenAIAsync(options, instructions, turns, tools, cancellation, requireTool);
        if (options.Kind == ModelKind.Gemini)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return await GeminiAsync(options, instructions, turns, tools, cancellation, requireTool); }
                catch (HttpRequestException error) when (attempt < 2 && error.StatusCode is
                    HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(350 * (attempt + 1)), cancellation);
                }
            }
        }
        throw new InvalidOperationException(L("Подключи модель в настройках помощника.", "Connect a model in the assistant settings."));
    }

    private async Task<ChatTurn> OpenAIAsync(ModelOptions options, string instructions, IReadOnlyList<ChatTurn> turns,
        IReadOnlyList<ModelTool> tools, CancellationToken cancellation, bool requireTool)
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
            tool_choice = requireTool ? "required" : "auto",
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
        using var request = new HttpRequestMessage(HttpMethod.Post, OllamaLocal.Address + "/api/chat")
        {
            Content = JsonContent.Create(new
            {
                model = options.Model, messages, stream = false, keep_alive = 0,
                think = options.Model.StartsWith("qwen3:", StringComparison.OrdinalIgnoreCase) ? (bool?)false : null,
                options = new { num_ctx = 4096, num_predict = 768, num_batch = 128, num_gpu = 0,
                    num_thread = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) },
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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (!response.IsSuccessStatusCode)
        {
            string message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden when request.RequestUri?.Host == "api.openai.com" =>
                    L("OpenAI не принял ключ. Проверь его и права проекта.", "OpenAI rejected the key. Check the key and project permissions."),
                HttpStatusCode.TooManyRequests when request.RequestUri?.Host == "api.openai.com" =>
                    L("OpenAI ограничил запрос. Проверь баланс API или повтори позже.", "OpenAI limited this request. Check API billing or try again later."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden when request.RequestUri?.Host == GeminiHost =>
                    L("Google Gemini отклонил запрос. Проверь API-ключ и доступ проекта в Google AI Studio.",
                        "Google Gemini rejected the request. Check the API key and project access in Google AI Studio."),
                HttpStatusCode.TooManyRequests when request.RequestUri?.Host == GeminiHost =>
                    L("Google Gemini ограничил запрос. Проверь квоту проекта в Google AI Studio или повтори позже.",
                        "Google Gemini limited the request. Check the project quota in Google AI Studio or try again later."),
                HttpStatusCode.BadRequest when request.RequestUri?.Host == GeminiHost =>
                    L("Google Gemini отклонил запрос (HTTP 400). Проверь API-ключ и выбранную модель в «Подключениях».",
                        "Google Gemini rejected the request (HTTP 400). Check the API key and selected model in Connections."),
                HttpStatusCode.NotFound => L("Модель недоступна. Выбери модель в «Подключениях».", "Model unavailable. Choose a model in Connections."),
                _ => L($"Модель недоступна (HTTP {(int)response.StatusCode}). Повтори запрос или открой «Подключения».",
                    $"Model unavailable (HTTP {(int)response.StatusCode}). Try again or open Connections.")
            };
            if ((int)response.StatusCode >= 500)
                throw new HttpRequestException(message, inner: null, response.StatusCode);
            throw new InvalidOperationException(message);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
    }
}
