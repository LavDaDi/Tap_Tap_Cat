using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TapTapCat;

internal enum JobStatus { Working, Waiting, Approval, Done, Stopped, Failed, Uncertain }
internal enum ModelKind { None, Ollama, OpenAI }
internal sealed record ModelOptions(ModelKind Kind = ModelKind.None, string Model = "", string Key = "");
internal sealed record JobFile(string Name, string Path);
internal sealed record ToolCall(string Id, string Name, string Arguments);
internal sealed record ChatTurn(string Role, string Text, ToolCall[]? Calls = null, string? CallId = null,
    JsonElement[]? OpenAIItems = null);
internal sealed record Reminder(string Id, string Title, DateTimeOffset Due);

internal sealed class AssistantJob
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public JobStatus Status { get; set; }
    public List<JobFile> Files { get; init; } = [];
    public List<JobFile> Results { get; init; } = [];
    public List<string> Links { get; init; } = [];
    public List<ChatTurn> Turns { get; init; } = [];
    public List<string> Steps { get; init; } = [];
    public ToolCall? Pending { get; set; }
    public string? ApprovalConnection { get; set; }
    public bool ExternalInProgress { get; set; }
}

internal sealed class AssistantStore : IDisposable
{
    private readonly SqliteConnection connection;
    internal string Root { get; }
    internal static AssistantStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TapTapCat", "Assistant"));

    static AssistantStore() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    internal AssistantStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(root);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "assistant.db"),
            Pooling = false
        }.ToString());
        connection.Open();
        using var schema = connection.CreateCommand();
        schema.CommandText = """
            CREATE TABLE IF NOT EXISTS jobs (id TEXT PRIMARY KEY, created INTEGER NOT NULL, data TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS reminders (id TEXT PRIMARY KEY, title TEXT NOT NULL, due INTEGER NOT NULL, notified INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS reminders_due ON reminders (notified, due);
            CREATE TABLE IF NOT EXISTS preferences (name TEXT PRIMARY KEY, value TEXT NOT NULL);
            """;
        schema.ExecuteNonQuery();
    }

    internal List<AssistantJob> LoadJobs()
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT data FROM jobs ORDER BY created DESC, rowid DESC";
        using var reader = command.ExecuteReader();
        var jobs = new List<AssistantJob>();
        while (reader.Read())
            if (JsonSerializer.Deserialize<AssistantJob>(reader.GetString(0)) is { } job)
                jobs.Add(job);
        return jobs;
    }

    internal void Save(AssistantJob job)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO jobs VALUES ($id,$created,$data) ON CONFLICT(id) DO UPDATE SET data=excluded.data";
        command.Parameters.AddWithValue("$id", job.Id);
        command.Parameters.AddWithValue("$created", job.Created.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(job));
        command.ExecuteNonQuery();
    }

    internal void AddReminder(Reminder reminder)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO reminders (id,title,due) VALUES ($id,$title,$due)";
        command.Parameters.AddWithValue("$id", reminder.Id);
        command.Parameters.AddWithValue("$title", reminder.Title);
        command.Parameters.AddWithValue("$due", reminder.Due.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    internal List<string> TakeDue(DateTimeOffset now)
    {
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT title FROM reminders WHERE notified=0 AND due <= $now ORDER BY due";
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        var titles = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                titles.Add(reader.GetString(0));
        if (titles.Count > 0)
        {
            command.CommandText = "UPDATE reminders SET notified=1 WHERE notified=0 AND due <= $now";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return titles;
    }

    internal T ReadSetting<T>(string name, T fallback, bool secret = false)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM preferences WHERE name=$name";
        command.Parameters.AddWithValue("$name", name);
        if (command.ExecuteScalar() is not string value)
            return fallback;
        try
        {
            if (secret)
                value = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
            return JsonSerializer.Deserialize<T>(value) ?? fallback;
        }
        catch (Exception error) when (error is JsonException or CryptographicException or FormatException)
        {
            return fallback;
        }
    }

    internal void WriteSetting<T>(string name, T value, bool secret = false)
    {
        string encoded = JsonSerializer.Serialize(value);
        if (secret)
            encoded = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(encoded), null, DataProtectionScope.CurrentUser));
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO preferences VALUES ($name,$value) ON CONFLICT(name) DO UPDATE SET value=excluded.value";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$value", encoded);
        command.ExecuteNonQuery();
    }

    public void Dispose() => connection.Dispose();
}
