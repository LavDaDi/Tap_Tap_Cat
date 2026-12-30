using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using TapTapCat;

internal static class SemanticSearchSmoke
{
    internal static async Task RunAsync(string root)
    {
        string folder = Path.Combine(root, "semantic-search");
        string nested = Path.Combine(folder, "nested");
        Directory.CreateDirectory(nested);
        string best = Path.Combine(nested, "estimate.md");
        const string passage = "Смета на замену плитки, покраску стен и шкафы для кухни.";
        await File.WriteAllTextAsync(best, passage);
        await File.WriteAllTextAsync(Path.Combine(folder, "travel.txt"), "Расписание поездов и маршруты.");
        await File.WriteAllTextAsync(Path.Combine(folder, "empty.txt"), "   ");
        await File.WriteAllTextAsync(Path.Combine(root, "outside.txt"), "This file is outside the chosen folder.");
        var fake = new EmbeddingApi();
        using var http = new HttpClient(fake);
        var search = new AssistantSemanticSearch(http);
        var result = await search.SearchAsync(folder, "бюджет на ремонт", CancellationToken.None);
        if (result.Hits.Length != 2 || result.Hits[0].FilePath != best || result.Hits[0].Quote != passage ||
            result.ScannedFiles != 2 || result.SkippedFiles != 1 || result.Limited)
            throw new InvalidOperationException("Semantic search must rank the related file and return its original excerpt.");
        if (fake.Texts.Any(text => text.Contains("outside", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Search must not send anything outside the selected folder to the model.");

        fake.Remote = true;
        int sent = fake.Texts.Count;
        try
        {
            await search.SearchAsync(folder, "ремонт", CancellationToken.None);
            throw new Exception("Search accepted a remote model.");
        }
        catch (InvalidOperationException) when (fake.Texts.Count == sent) { }
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await search.SearchAsync(folder, "ремонт", canceled.Token);
            throw new Exception("Search ignored cancellation.");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS semantic search ranks related passages, stays in the selected folder and rejects remote models");
    }

    private sealed class EmbeddingApi : HttpMessageHandler
    {
        internal List<string> Texts { get; } = [];
        internal bool Remote { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri?.Host != "127.0.0.1" || request.Method != HttpMethod.Post)
                throw new InvalidOperationException("Expected a request to local Ollama.");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (json.RootElement.GetProperty("model").GetString() != AssistantSemanticSearch.Model)
                throw new InvalidOperationException("The same model must embed queries and documents.");
            return request.RequestUri.AbsolutePath switch
            {
                "/api/show" => Reply(new { capabilities = new[] { "embedding" }, remote_host = Remote ? "remote.invalid" : "" }),
                "/api/embed" => Reply(new { embeddings = json.RootElement.GetProperty("input").EnumerateArray()
                    .Select(element => Embed(element.GetString()!)).ToArray() }),
                _ => throw new InvalidOperationException("Unexpected search endpoint.")
            };
        }

        private int[] Embed(string text)
        {
            Texts.Add(text);
            return text.Contains("бюджет", StringComparison.OrdinalIgnoreCase) || text.Contains("Смета", StringComparison.OrdinalIgnoreCase)
                ? [2, 0] : [0, 3];
        }

        private static HttpResponseMessage Reply<T>(T content) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(content) };
    }
}
