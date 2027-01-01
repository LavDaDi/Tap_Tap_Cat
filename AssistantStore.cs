using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace TapTapCat;

internal enum JobStatus { Working, Waiting, Approval, Done, Stopped, Failed, Uncertain, Paused, Cancelled, Queued }
internal enum ModelKind { None, Ollama, OpenAI, Gemini }
internal sealed record ModelOptions(ModelKind Kind = ModelKind.None, string Model = "", string Key = "");
internal sealed record JobFile(string Name, string Path);
internal sealed record ToolCall(string Id, string Name, string Arguments);
internal sealed record SavedFileEdit(string? Path, string? Diff, string? BackupPath);
internal sealed record FileEditPreferences(bool AutoApply = true, bool CreateBackup = true);
internal enum CatAccess { Careful, Dangerous }
internal sealed record ChatTurn(string Role, string Text, ToolCall[]? Calls = null, string? CallId = null,
    JsonElement[]? OpenAIItems = null, JsonElement[]? GeminiParts = null, string? GeminiModel = null,
    SavedFileEdit? FileEdit = null, string[]? TransferPaths = null, bool PlanStageRequest = false);
internal sealed record Reminder(string Id, string Title, DateTimeOffset Due, string? JobId);
internal enum ReminderCancellation { Cancelled, AlreadyNotified, NotActive }

internal sealed record SavedProjectDraft(ChatTurn Reply, Dictionary<string, string> Originals);

internal sealed class AssistantExecutionPlan
{
    public int GoalTurn { get; init; }
    public string[] Stages { get; set; } = [];
    public Dictionary<int, string> StageResults { get; init; } = [];
    public int Completed { get; set; }
    public bool WaitBetweenStages { get; set; }
    public int? ActiveTurn { get; set; }
    public bool Approved { get; set; }
    public bool DraftPending { get; set; } = true;
    public bool AwaitingFileReview { get; set; }
    public bool Cancelled { get; set; }
    [JsonIgnore]
    public bool IsClosed => Cancelled || IsFinished;
    [JsonIgnore]
    public bool IsFinished => Stages.Length > 0 && Completed == Stages.Length;
}

internal sealed class ProjectCheckpoint
{
    public required string Request { get; init; }
    public required string Root { get; init; }
    public required List<ChatTurn> Turns { get; init; }
    public List<string> Clarifications { get; init; } = [];
    public int IncludedClarifications { get; set; }
    public int Steps { get; set; }
    public int RemainingReads { get; set; } = 28;
    public int RemainingReadChars { get; set; } = 150_000;
    public bool ActionFailed { get; set; }
    public SavedProjectDraft? Draft { get; set; }
    public Dictionary<string, string> Reads { get; set; } = [];
    public Dictionary<string, string> FailedCommands { get; init; } = [];
    public Dictionary<string, string> CompletedCommands { get; init; } = [];
}

internal sealed class AssistantJob : INotifyPropertyChanged
{
    private JobStatus status;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public JobStatus Status
    {
        get => status;
        set
        {
            if (value == status)
                return;
            status = value;
            PropertyChanged?.Invoke(this, new(nameof(StatusLabel)));
        }
    }
    [JsonIgnore]
    public string StatusLabel => AssistantWindow.DescribeJobStatus(Status);
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool UnreadCompletion { get; set; }
    public List<JobFile> Files { get; init; } = [];
    public List<JobFile> Results { get; init; } = [];
    public List<string> Links { get; init; } = [];
    public List<ChatTurn> Turns { get; init; } = [];
    public List<string> Steps { get; init; } = [];
    public Dictionary<int, int> StepRequests { get; init; } = [];
    public ToolCall? Pending { get; set; }
    public string? ApprovalConnection { get; set; }
    public bool ExternalInProgress { get; set; }
    public bool ChoosingReminder { get; set; }
    public string? EditablePath { get; set; }
    public bool EditProject { get; set; }
    public FileEditPreferences FilePreferences { get; set; } = new();
    public bool PlanningEnabled { get; set; }
    public bool PlanAutoApprove { get; set; }
    public AssistantExecutionPlan? ExecutionPlan { get; set; }
    public ProjectCheckpoint? ProjectCheckpoint { get; set; }
    public int? FileTransferStart { get; set; }
    public int? FileReturnStart { get; set; }
    public TransferDetails? LastTransfer { get; set; }
    public string? InspectedProjectDirectory { get; set; }
    public List<TransferReceipt> Transfers { get; init; } = [];
    public TransferSearch? TransferSearch { get; set; }
    public TransferSelection? PendingTransferSelection { get; set; }
    public bool RestoreFileLayout { get; set; }
    public TransferObservations? ObservedTransferFiles { get; set; }

    internal void AddStep(string text)
    {
        int request = Turns.FindLastIndex(turn => turn.Role == "user");
        if (request >= 0)
            StepRequests[Steps.Count] = request;
        Steps.Add(text);
    }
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
            CREATE TABLE IF NOT EXISTS reminders (id TEXT PRIMARY KEY, title TEXT NOT NULL, due INTEGER NOT NULL, notified INTEGER NOT NULL DEFAULT 0,
                job_id TEXT, cancelled INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS preferences (name TEXT PRIMARY KEY, value TEXT NOT NULL);
            """;
        schema.ExecuteNonQuery();
        MigrateReminders();
    }

    private void MigrateReminders()
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM pragma_table_info('reminders') WHERE name='job_id')";
        if ((long)command.ExecuteScalar()! == 0)
        {
            command.CommandText = """
                ALTER TABLE reminders ADD COLUMN job_id TEXT;
                ALTER TABLE reminders ADD COLUMN cancelled INTEGER NOT NULL DEFAULT 0;
                UPDATE reminders SET job_id = substr(id, 1, 32)
                    WHERE substr(id, 33, 1) = '-' AND EXISTS
                        (SELECT 1 FROM jobs WHERE jobs.id = substr(reminders.id, 1, 32));
                """;
            command.ExecuteNonQuery();
        }
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS reminders_active_due ON reminders (notified, cancelled, due);
            CREATE INDEX IF NOT EXISTS reminders_job ON reminders (job_id, notified, cancelled);
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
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

    internal bool AddReminder(Reminder reminder)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO reminders (id,title,due,job_id) VALUES ($id,$title,$due,$job)";
        command.Parameters.AddWithValue("$id", reminder.Id);
        command.Parameters.AddWithValue("$title", reminder.Title);
        command.Parameters.AddWithValue("$due", reminder.Due.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$job", (object?)reminder.JobId ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 0)
            return true;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM reminders WHERE id=$id AND notified=0 AND cancelled=0)";
        return (long)command.ExecuteScalar()! != 0;
    }

    internal List<Reminder> ActiveReminders(string? jobId = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id,title,due,job_id FROM reminders WHERE notified=0 AND cancelled=0";
        if (jobId is not null)
        {
            command.CommandText += " AND job_id=$job";
            command.Parameters.AddWithValue("$job", jobId);
        }
        command.CommandText += " ORDER BY due,id";
        using var reader = command.ExecuteReader();
        var reminders = new List<Reminder>();
        while (reader.Read())
            reminders.Add(new(reader.GetString(0), reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return reminders;
    }

    internal ReminderCancellation CancelReminder(string id)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$id", id);
        command.CommandText = "UPDATE reminders SET cancelled=1 WHERE id=$id AND notified=0 AND cancelled=0";
        var result = ReminderCancellation.Cancelled;
        if (command.ExecuteNonQuery() == 0)
        {
            command.CommandText = "SELECT notified FROM reminders WHERE id=$id";
            result = command.ExecuteScalar() is 1L ? ReminderCancellation.AlreadyNotified : ReminderCancellation.NotActive;
        }
        transaction.Commit();
        return result;
    }

    internal bool DeleteJob(string id, bool cancelReminders)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$id", id);
        command.CommandText = "DELETE FROM jobs WHERE id=$id";
        if (command.ExecuteNonQuery() == 0)
            return false;
        command.Parameters.AddWithValue("$cancel", cancelReminders);
        command.CommandText = """
            UPDATE reminders
                SET job_id=NULL, cancelled=CASE WHEN $cancel=1 AND notified=0 THEN 1 ELSE cancelled END
                WHERE job_id=$id
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    internal List<string> TakeDue(DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM reminders WHERE notified=0 AND cancelled=0 AND due <= $now)";
        if ((long)command.ExecuteScalar()! == 0)
            return [];

        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = "SELECT title FROM reminders WHERE notified=0 AND cancelled=0 AND due <= $now ORDER BY due,id";
        var titles = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                titles.Add(reader.GetString(0));
        if (titles.Count > 0)
        {
            command.CommandText = "UPDATE reminders SET notified=1 WHERE notified=0 AND cancelled=0 AND due <= $now";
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
