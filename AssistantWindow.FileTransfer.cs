using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

public partial class AssistantWindow
{
    private const string TransferToolName = "propose_file_transfer";
    private static readonly ModelTool ProposeFileTransfer = ModelTool.Create(TransferToolName,
        "Prepare a preview of copying or moving one file between two existing folders. " +
        "For each folder use downloads, desktop, documents, project, or an exact absolute folder path supplied by the user.",
        ("operation", "string"), ("source_folder", "string"), ("file_name", "string"), ("destination_folder", "string"));

    private static bool IsFileTransferRequest(string request) =>
        !IsDesktopMoveRequest(request) && Regex.IsMatch(request,
            @"^(?:пожалуйста,?\s+|please\s+)?(?:скопируй|скопировать|перенеси|перемести|сделай копию|можешь (?:скопировать|перенести|переместить)|copy|move|make a copy of)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        Regex.IsMatch(request, @"(?:\b(?:файл[а-я]*|из загрузок|file|downloads)\b|\.[\p{L}\d]{1,12}\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private async Task SubmitFileTransferAsync(AssistantJob job, ModelOptions options, string request)
    {
        if (options.Kind == ModelKind.None)
        {
            VoiceState.Text = L("Подключи или возобнови модель для подготовки переноса.", "Connect or resume a model to prepare the transfer.");
            return;
        }

        AssistantRunner.SkipOutstanding(job);
        projectPreviews.Remove(job.Id);
        filePreviews.Remove(job.Id);
        job.ProjectCheckpoint = null;
        job.FileTransferStart ??= job.Turns.Count;
        job.Turns.Add(new("user", request));
        SelectNewJob(job);
        deletionTarget = null;
        Prompt.Clear();
        VoiceState.Text = "";

        await RunAsync(async cancellation =>
        {
            job.Status = JobStatus.Working;
            runner.Record(job);
            try { await ProcessFileTransferAsync(job, options, cancellation); }
            catch (OperationCanceledException)
            {
                job.FileTransferStart = null;
                SetInterruptedStatus(job);
            }
            catch (Exception error) { SetProjectFailure(job, error); }
            finally { runner.Record(job); }
        });
    }

    private async Task ProcessFileTransferAsync(AssistantJob job, ModelOptions options, CancellationToken cancellation)
    {
        var turns = job.Turns.Skip(job.FileTransferStart!.Value).Where(turn => turn.Role is "user" or "assistant").ToArray();
        const string instructions =
            "Help the user copy or move one file between folders. Use propose_file_transfer when the user has specified " +
            "the exact file name, source folder and destination folder. Use known folder aliases or only absolute folder paths the user actually supplied. " +
            "The destination must be an existing folder. When the request is to make a copy and put it elsewhere, use copy to retain the original. " +
            "Use answer_file_question to ask in the user's language for missing details. Do not invent file names or folders.";
        var reply = await models.NextAsync(options, instructions, turns, [ProposeFileTransfer, AnswerQuestion], cancellation, requireTool: true);
        cancellation.ThrowIfCancellationRequested();
        if (reply.Calls is not { Length: 1 } calls)
        {
            job.Turns.Add(new("assistant", string.IsNullOrWhiteSpace(reply.Text)
                ? L("Укажи имя файла, исходную папку и папку назначения.", "Specify the file name, source folder and destination folder.")
                : reply.Text));
            job.Status = JobStatus.Waiting;
            return;
        }

        var call = calls[0];
        using var args = JsonDocument.Parse(call.Arguments);
        if (call.Name == AnswerQuestion.Name)
        {
            AnswerQuestion.Validate(args.RootElement);
            job.Turns.Add(new("assistant", args.RootElement.GetProperty("text").GetString()!));
            job.Status = JobStatus.Waiting;
            return;
        }
        if (call.Name != TransferToolName)
            throw new InvalidOperationException(L("Модель вернула неизвестное действие.", "The model returned an unknown action."));
        ProposeFileTransfer.Validate(args.RootElement);
        var values = args.RootElement;
        bool move = values.GetProperty("operation").GetString() switch
        {
            "move" => true,
            "copy" => false,
            _ => throw new ArgumentException(L("Укажи, нужно скопировать файл или перенести его.", "Specify whether to copy or move the file."))
        };
        var userMessages = turns.Where(turn => turn.Role == "user").Select(turn => turn.Text).ToArray();
        string source = ResolveTransferFolder(values.GetProperty("source_folder").GetString()!, job, userMessages);
        string destination = ResolveTransferFolder(values.GetProperty("destination_folder").GetString()!, job, userMessages);
        string fileName = values.GetProperty("file_name").GetString()!;
        if (!userMessages.Any(message => message.Contains(fileName, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(L("Укажи точное имя файла.", "Specify the exact file name."));
        var transfer = AssistantFileTransfer.Prepare(source, fileName, destination, move);
        if (!await ReviewProjectActionAsync(job, call, transfer.Review, cancellation))
        {
            job.FileTransferStart = null;
            return;
        }

        cancellation.ThrowIfCancellationRequested();
        job.FileTransferStart = null;
        job.Status = JobStatus.Working;
        workStage = move ? L("Переношу файл…", "Moving file…") : L("Копирую файл…", "Copying file…");
        job.ExternalInProgress = true;
        job.AddStep(transfer.Review);
        runner.Record(job);
        try { await Task.Run(() => transfer.ExecuteAsync(cancellation), cancellation); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            job.ExternalInProgress = false;
            throw;
        }
        job.Turns.Add(new("assistant", move
            ? L($"Файл перенесён в «{transfer.Destination}».", $"File moved to “{transfer.Destination}”.")
            : L($"Копия сохранена в «{transfer.Destination}».", $"Copy saved to “{transfer.Destination}”.")));
        job.ExternalInProgress = false;
        job.Status = JobStatus.Done;
    }

    private static string ResolveTransferFolder(string input, AssistantJob job, string[] userMessages)
    {
        string folder = input.Trim();
        string? known = folder.ToLowerInvariant() switch
        {
            "downloads" => AssistantFileTransfer.DownloadsFolder(),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "project" when job.EditProject => job.EditablePath,
            _ => null
        };
        if (known is null && (!Path.IsPathFullyQualified(folder) || !userMessages.Any(message =>
            message.Replace('/', '\\').Contains(folder.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException(L("Укажи существующую папку полным путём или назови системную папку.",
                "Enter the full path of an existing folder or name a known Windows folder."));
        string path = known ?? folder;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException(L($"Папка недоступна: {folder}", $"Folder unavailable: {folder}"));
        return Path.GetFullPath(path);
    }
}
