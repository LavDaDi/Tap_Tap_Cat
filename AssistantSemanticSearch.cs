using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record SemanticSearchHit(string FilePath, string Location, string Quote, double Score);
internal sealed record SemanticSearchResult(SemanticSearchHit[] Hits, int ScannedFiles, int SkippedFiles, bool Limited);

internal sealed class AssistantSemanticSearch(HttpClient http)
{
    internal const string Model = "bge-m3";
    private const int FileLimit = 300;
    private const int ChunkLimit = 1500;
    private const int DocumentLimit = 96_000;
    private const int BatchSize = 24;
    private const long MaximumFileBytes = 25 * 1024 * 1024;
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
    };

    internal async Task<SemanticSearchResult> SearchAsync(string folder, string query, CancellationToken cancellation,
        IProgress<int>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException(L("Выбери папку для поиска.", "Choose a folder to search."));
        query = query.Trim();
        if (query.Length is 0 or > 1000)
            throw new ArgumentException(L("Введи запрос длиной до 1000 символов.", "Enter a query of up to 1000 characters."));
        string root = Path.GetFullPath(folder);
        EditableFile.RejectReparsePoints(root);
        await RequireLocalModelAsync(cancellation);
        float[] queryVector = (await EmbedAsync([query], cancellation))[0];
        var matches = new Dictionary<string, SemanticSearchHit>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<Passage>(BatchSize);
        int scanned = 0, skipped = 0, processed = 0;
        bool limited = false;
        foreach (string path in Directory.EnumerateFiles(root, "*", Enumeration))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!AssistantFiles.Supports(path))
                continue;
            if (scanned + skipped == FileLimit || processed == ChunkLimit)
            {
                limited = true;
                break;
            }

            var passages = ReadDocument(path, cancellation);
            if (passages is null || passages.Parts.Count == 0)
            {
                skipped++;
                continue;
            }

            scanned++;
            limited |= passages.Limited;
            foreach (var passage in passages.Parts)
            {
                if (processed == ChunkLimit)
                {
                    limited = true;
                    break;
                }
                batch.Add(passage);
                processed++;
                if (batch.Count == BatchSize)
                    await RankBatchAsync();
            }
            progress?.Report(scanned);
        }
        if (batch.Count != 0)
            await RankBatchAsync();
        cancellation.ThrowIfCancellationRequested();
        return new(matches.Values.OrderByDescending(match => match.Score).ThenBy(match => match.FilePath)
            .Take(10).ToArray(), scanned, skipped, limited);

        async Task RankBatchAsync()
        {
            float[][] vectors = await EmbedAsync(batch.Select(item => item.Text).ToArray(), cancellation);
            for (int i = 0; i < batch.Count; i++)
            {
                var part = batch[i];
                double score = Similarity(queryVector, vectors[i]);
                if (!matches.TryGetValue(part.Path, out var previous) || score > previous.Score)
                    matches[part.Path] = new(part.Path, part.Location, part.Text, score);
            }
            batch.Clear();
        }
    }

    private static DocumentPassages? ReadDocument(string path, CancellationToken cancellation)
    {
        try
        {
            EditableFile.RejectReparsePoints(path);
            if (new FileInfo(path).Length > MaximumFileBytes)
                return null;
            var passages = new List<Passage>();
            string extension = Path.GetExtension(path);
            if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                using var pdf = PdfDocument.Open(path);
                int characters = 0;
                int lastPage = Math.Min(120, pdf.NumberOfPages);
                for (int page = 1; page <= lastPage; page++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string text = ContentOrderTextExtractor.GetText(pdf.GetPage(page));
                    int count = Math.Min(text.Length, DocumentLimit - characters);
                    AddPassages(passages, path, L($"Страница {page}", $"Page {page}"), text[..count]);
                    characters += count;
                    if (text.Length > count || characters == DocumentLimit && page < pdf.NumberOfPages)
                        return new(passages, true);
                }
                return new(passages, lastPage < pdf.NumberOfPages);
            }

            if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            {
                string text = AssistantFiles.ReadWord(path);
                cancellation.ThrowIfCancellationRequested();
                AddPassages(passages, path, "", text[..Math.Min(text.Length, DocumentLimit)]);
                return new(passages, text.Length > DocumentLimit);
            }

            using var reader = File.OpenText(path);
            var buffer = new char[DocumentLimit];
            int length = reader.ReadBlock(buffer, 0, buffer.Length);
            AddPassages(passages, path, "", new string(buffer, 0, length));
            return new(passages, !reader.EndOfStream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            PdfDocumentFormatException or System.Xml.XmlException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static void AddPassages(List<Passage> passages, string path, string location, string text)
    {
        const int length = 750, overlap = 100;
        for (int start = 0; start < text.Length;)
        {
            int end = Math.Min(text.Length, start + length);
            if (end < text.Length)
            {
                int boundary = text.LastIndexOfAny(['\n', ' '], end - 1, overlap);
                if (boundary >= start)
                    end = boundary + 1;
                else if (char.IsHighSurrogate(text[end - 1]))
                    end--;
            }
            string snippet = text[start..end].Trim();
            if (snippet.Length != 0)
            {
                var label = location.Length == 0
                    ? L($"Фрагмент {passages.Count + 1}", $"Passage {passages.Count + 1}") : location;
                passages.Add(new(path, label, snippet));
            }
            if (end == text.Length)
                break;
            start = end - overlap;
            if (char.IsLowSurrogate(text[start]))
                start--;
        }
    }

    private async Task RequireLocalModelAsync(CancellationToken cancellation)
    {
        using var response = await http.PostAsJsonAsync(OllamaLocal.Address + "/api/show", new { model = Model }, cancellation);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException(L("Установи модель поиска в Ollama командой ollama pull bge-m3.",
                "Install the search model in Ollama with ollama pull bge-m3."));
        response.EnsureSuccessStatusCode();
        using var data = await ReadJsonAsync(response, cancellation);
        var root = data.RootElement;
        if (HasRemoteValue("remote_host") || HasRemoteValue("remote_model") ||
            !root.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Array ||
            !capabilities.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == "embedding"))
            throw new InvalidOperationException(L("Для поиска нужна локальная модель Ollama bge-m3 с поддержкой эмбеддингов.",
                "Search needs a local Ollama bge-m3 model that supports embeddings."));

        bool HasRemoteValue(string key) =>
            root.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null &&
            (value.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(value.GetString()));
    }

    private async Task<float[][]> EmbedAsync(string[] text, CancellationToken cancellation)
    {
        using var response = await http.PostAsJsonAsync(OllamaLocal.Address + "/api/embed",
            new { model = Model, input = text, truncate = false }, cancellation);
        response.EnsureSuccessStatusCode();
        using var data = await ReadJsonAsync(response, cancellation);
        var vectors = data.RootElement.GetProperty("embeddings").Deserialize<float[][]>();
        if (vectors is null || vectors.Length != text.Length)
            throw InvalidVectors();
        return vectors;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellation);
    }

    private static double Similarity(float[] query, float[] vector)
    {
        if (query.Length == 0 || query.Length != vector.Length)
            throw InvalidVectors();
        double product = 0, queryNorm = 0, vectorNorm = 0;
        for (int i = 0; i < query.Length; i++)
        {
            product += (double)query[i] * vector[i];
            queryNorm += (double)query[i] * query[i];
            vectorNorm += (double)vector[i] * vector[i];
        }
        double score = product / Math.Sqrt(queryNorm * vectorNorm);
        return double.IsFinite(score) ? score : throw InvalidVectors();
    }

    private static InvalidDataException InvalidVectors() => new(L("Ollama вернул некорректные данные поиска.",
        "Ollama returned invalid search data."));

    private sealed record Passage(string Path, string Location, string Text);
    private sealed record DocumentPassages(List<Passage> Parts, bool Limited);
}
