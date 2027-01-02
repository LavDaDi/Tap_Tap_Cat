using System;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace TapTapCat;

public partial class AssistantWindow
{
    private void OnJobStageChanged(AssistantJob job, string stage)
    {
        if (job == activeJob)
            SetWorkStage(stage);
    }

    private void SetWorkStage(string? stage)
    {
        if (stage == workStage)
            return;
        workStage = stage;
        RefreshWorkProgress();
    }

    private void RefreshWorkProgress()
    {
        if (exiting)
            return;
        bool working = active is not null && selected is { Status: JobStatus.Working } && selected == activeJob;
        WorkProgress.Visibility = WorkStage.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        WorkStage.Text = !working ? "" : stopRequest is not null ? L("Останавливаю поручение…", "Stopping the task…") :
            pauseRequested ? L("Ставлю поручение на паузу…", "Pausing the task…") :
            workStage ?? L("Подготавливаю поручение…", "Preparing the task…");
    }

    internal static string ModelWorkStage(ModelOptions options, string? path = null)
    {
        string model = AssistantModels.CloudName(options.Kind) ?? L("локальной модели", "the local model");
        return path is null
            ? L($"Жду ответ {model}…", $"Waiting for {model}…")
            : L($"Жду ответ {model} по файлу «{StageTarget(path)}»…", $"Waiting for {model} about “{StageTarget(path)}”…");
    }

    internal static string AttachmentWorkStage(AssistantJob job, int index) => index > 0 && index <= job.Files.Count
        ? L($"Читаю вложение «{StageTarget(job.Files[index - 1].Name)}»…",
            $"Reading attachment “{StageTarget(job.Files[index - 1].Name)}”…")
        : L("Читаю вложение…", "Reading an attachment…");

    private static string StageTarget(string path) => path.Replace('\r', ' ').Replace('\n', ' ');

    private static string TransferWorkStage(string action, string path, int index, int total) =>
        $"{action} «{StageTarget(Path.GetFileName(path))}»{(total > 1 ? $" · {index}/{total}" : "")}…";

    private string? ReportProjectRead(AssistantJob job, ToolCall call)
    {
        try
        {
            using var args = JsonDocument.Parse(call.Arguments);
            var root = args.RootElement;
            if (call.Name == ReadProjectFile.Name && root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String &&
                path.GetString() is { Length: > 0 } file)
            {
                SetWorkStage(L($"Читаю «{StageTarget(file)}»…", $"Reading “{StageTarget(file)}”…"));
                return file;
            }
            SetWorkStage(call.Name switch
            {
                "find_project_files" => L("Ищу файлы проекта…", "Finding project files…"),
                "search_project" => L("Ищу по содержимому проекта…", "Searching project contents…"),
                "read_attachment" when root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number &&
                    index.TryGetInt32(out int ordinal) => AttachmentWorkStage(job, ordinal),
                _ => L("Проверяю данные проекта…", "Checking project data…")
            });
        }
        catch (JsonException)
        {
            SetWorkStage(L("Проверяю запрос к проекту…", "Checking the project request…"));
        }
        return null;
    }
}
