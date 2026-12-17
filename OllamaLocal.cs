using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record LocalModel(string Name, long Bytes);
internal sealed record ModelDownloadProgress(string Stage, long Completed = 0, long Total = 0);

internal sealed class OllamaLocal(HttpClient http, Func<ulong>? availableMemory = null)
{
    internal const string Address = "http://127.0.0.1:11434";
    internal const long GiB = 1024L * 1024 * 1024;
    private const long MemoryReserve = 3 * GiB;
    private const long MaxModelBytes = 5 * GiB;
    private readonly Func<ulong> available = availableMemory ?? Native.AvailablePhysicalMemory;

    internal LocalModel Recommendation => Fits(new("qwen3:4b", 2_500_000_000))
        ? new("qwen3:4b", 2_500_000_000) : new("qwen3:1.7b", 1_400_000_000);

    internal bool Fits(LocalModel model) => model.Bytes is > 0 and <= MaxModelBytes &&
        available() >= (ulong)(model.Bytes + MemoryReserve);

    internal void RequireMemory(LocalModel model)
    {
        if (!Fits(model))
            throw new InvalidOperationException(L(
                "Для этой модели сейчас мало свободной памяти или она слишком велика для режима с ограниченной нагрузкой. Закрой тяжёлые программы или выбери более лёгкую модель.",
                "This model is too large for the low-load mode or there is not enough free memory. Close demanding apps or choose a smaller model."));
    }

    internal async Task<IReadOnlyList<LocalModel>?> FindAsync(CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var response = await http.GetAsync(Address + "/api/tags", HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var result = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
            return result.RootElement.GetProperty("models").EnumerateArray()
                .Select(model => new LocalModel(model.GetProperty("name").GetString() ?? "", model.GetProperty("size").GetInt64()))
                .Where(model => model.Bytes > 0 && !model.Name.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) &&
                    !model.Name.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { return null; }
    }

    internal async Task<bool> SupportsToolsAsync(string name, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await http.PostAsJsonAsync(Address + "/api/show", new { model = name }, deadline.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var result = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
        var root = result.RootElement;
        return !HasRemoteValue(root, "remote_host") && !HasRemoteValue(root, "remote_model") &&
            root.TryGetProperty("capabilities", out var capabilities) &&
            capabilities.EnumerateArray().Any(capability => capability.GetString() == "tools");
    }

    private static bool HasRemoteValue(JsonElement model, string key) =>
        model.TryGetProperty(key, out var value) && !string.IsNullOrWhiteSpace(value.GetString());

    internal static LocalModel? FindModel(IReadOnlyList<LocalModel> models, string name) =>
        models.FirstOrDefault(model => string.Equals(model.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(model.Name, name + ":latest", StringComparison.OrdinalIgnoreCase));

    internal async Task DownloadAsync(LocalModel model, IProgress<ModelDownloadProgress> progress, CancellationToken cancellation)
    {
        RequireMemory(model);
        var modelFolder = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
        string path = string.IsNullOrWhiteSpace(modelFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Path.GetFullPath(modelFolder);
        string? drive = Path.GetPathRoot(path);
        if (drive is not null && new DriveInfo(drive).AvailableFreeSpace < model.Bytes + GiB)
            throw new InvalidOperationException(L("На диске мало места для модели. Освободи место и повтори.",
                "There is not enough disk space for the model. Free some space and try again."));

        using var request = new HttpRequestMessage(HttpMethod.Post, Address + "/api/pull")
        {
            Content = JsonContent.Create(new { model = model.Name, stream = true })
        };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        using var reader = new StreamReader(stream);
        var layers = new Dictionary<string, (long Completed, long Total)>();
        var clock = Stopwatch.StartNew();
        long lastUpdate = -150;
        while (true)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            string? line = await reader.ReadLineAsync(deadline.Token);
            if (line is null)
                break;
            using var update = JsonDocument.Parse(line);
            var root = update.RootElement;
            if (root.TryGetProperty("error", out var error))
                throw new InvalidOperationException(error.GetString());

            string stage = root.GetProperty("status").GetString() ?? "";
            if (stage == "success")
                return;

            if (root.TryGetProperty("digest", out var digest) && root.TryGetProperty("total", out var total))
                layers[digest.GetString() ?? ""] = (root.TryGetProperty("completed", out var completed) ? completed.GetInt64() : 0,
                    total.GetInt64());
            if (clock.ElapsedMilliseconds - lastUpdate < 150)
                continue;
            progress.Report(new(stage, layers.Values.Sum(layer => layer.Completed),
                Math.Max(model.Bytes, layers.Values.Sum(layer => layer.Total))));
            lastUpdate = clock.ElapsedMilliseconds;
        }

        throw new IOException(L("Загрузка модели прервалась. Нажми «Скачать модель», чтобы повторить.",
            "The download was interrupted. Select Download model to try again."));
    }

    internal async Task ReleaseAsync(string name)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            using var response = await http.PostAsJsonAsync(Address + "/api/generate",
                new { model = name, keep_alive = 0, stream = false }, deadline.Token);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or ObjectDisposedException) { }
    }
}
