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
        "Prepare a preview of copying or moving files and whole folders from one parent folder to another. " +
        "Put exact file names in file_names and exact folder names in folder_names. Use an empty array for an unused group. " +
        "Use [\"*\"] in file_names only if the user explicitly requests all files directly in the source folder. " +
        "For each folder use downloads, desktop, documents, project, or an exact absolute folder path supplied by the user.",
        ("operation", "string"), ("source_folder", "string"), ("file_names", "string[]"),
        ("folder_names", "string[]"), ("destination_folder", "string"));

    private static bool IsFileTransferRequest(string request) =>
        !IsDesktopMoveRequest(request) && Regex.IsMatch(request,
            @"^(?:пожалуйста,?\s+|please\s+)?(?:скопируй|скопировать|перенеси|перенести|перемести|переместить|сделай копию|можешь (?:скопировать|перенести|переместить)|copy|move|make a copy of)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        Regex.IsMatch(request, @"(?:\b(?:файл[а-я]*|папк[а-я]*|папок|каталог[а-я]*|из загрузок|files?|folders?|director(?:y|ies)|downloads)\b|\.[\p{L}\d]{1,12}\b|[a-z]:[\\/]|\\\\)",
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

        await RunFileTransferAsync(job, options);
    }

    private Task RunFileTransferAsync(AssistantJob job, ModelOptions options) =>
        RunAsync(async cancellation =>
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
        }, job);

    private async Task ProcessFileTransferAsync(AssistantJob job, ModelOptions options, CancellationToken cancellation)
    {
        var turns = job.Turns.Skip(job.FileTransferStart!.Value).Where(turn => turn.Role is "user" or "assistant").ToArray();
        const string instructions =
            "Help the user copy or move files and folders between two existing parent folders. Use propose_file_transfer once " +
            "when the user has specified both parent folders and the exact names of items to transfer, or explicitly requested all files. " +
            "An absolute path to a source item supplies its name and parent folder. A name of a folder means to transfer the whole folder " +
            "with all its contents under the destination folder. Do not list its children individually. " +
            "All files means files directly in that folder, without subfolders. Ask for clarification for a filter or an unnamed folder tree. " +
            "Use known folder aliases or only absolute folder paths the user actually supplied. " +
            "The destination must be an existing folder. When the request is to make a copy and put it elsewhere, use copy to retain the original. " +
            "Use answer_file_question to ask in the user's language for missing details. Do not invent file names or folders.";
        var reply = await models.NextAsync(options, instructions, turns, [ProposeFileTransfer, AnswerQuestion], cancellation, requireTool: true);
        cancellation.ThrowIfCancellationRequested();
        if (reply.Calls is not { Length: 1 } calls)
        {
            job.Turns.Add(new("assistant", string.IsNullOrWhiteSpace(reply.Text)
                ? L("Укажи имена файлов или папок и куда их поместить.",
                    "Specify the file or folder names and where to put them.")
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
            _ => throw new ArgumentException(L("Укажи, нужно копирование или перенос.", "Specify whether to copy or move."))
        };
        var userMessages = turns.Where(turn => turn.Role == "user").Select(turn => turn.Text).ToArray();
        string source = ResolveTransferFolder(values.GetProperty("source_folder").GetString()!, job, userMessages);
        string destination = ResolveTransferFolder(values.GetProperty("destination_folder").GetString()!, job, userMessages);
        var fileNames = values.GetProperty("file_names").EnumerateArray().Select(value => value.GetString()!).ToArray();
        var folderNames = values.GetProperty("folder_names").EnumerateArray().Select(value => value.GetString()!).ToArray();
        VerifyRequestedItems(fileNames, folderNames, userMessages);
        int requestIndex = job.Turns.FindLastIndex(turn => turn.Role == "user");
        var (batch, details) = await Task.Run(() =>
        {
            var prepared = AssistantFileTransferBatch.Prepare(source, fileNames, folderNames, destination, move, cancellation);
            return (prepared, prepared.Describe(requestIndex, destination));
        }, cancellation);
        job.LastTransfer = details;
        string review = batch.Review;
        if (!await ReviewProjectActionAsync(job, call, review, cancellation))
        {
            job.FileTransferStart = null;
            return;
        }

        cancellation.ThrowIfCancellationRequested();
        job.FileTransferStart = null;
        job.Status = JobStatus.Working;
        workStage = move ? L("Переношу…", "Moving…") : L("Копирую…", "Copying…");
        job.ExternalInProgress = true;
        job.AddStep(review);
        runner.Record(job);
        var (completed, error) = await Task.Run(() => batch.ExecuteAsync(cancellation));
        job.ExternalInProgress = false;
        if (error is null)
        {
            string operation = move ? L("Перенос завершён.", "Move complete.") : L("Копирование завершено.", "Copy complete.");
            job.Turns.Add(new("assistant", $"{operation} {batch.Scope}.\n\n{batch.DescribeCompleted(completed)}"));
            job.Status = JobStatus.Done;
            return;
        }

        bool stopped = error is OperationCanceledException;
        string reason = stopped ? L("Операция остановлена.", "Transfer stopped.") : error.Message;
        string progress = L($"Обработано позиций: {completed} из {batch.Count}.", $"Items transferred: {completed} of {batch.Count}.");
        string paths = completed > 0 ? $"\n\n{batch.DescribeCompleted(completed)}" : "";
        job.Turns.Add(new("assistant", $"{reason}\n\n{progress}{paths}"));
        job.Status = stopped ? JobStatus.Stopped : JobStatus.Failed;
    }

    private static void VerifyRequestedItems(string[] fileNames, string[] folderNames, string[] userMessages)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        bool allFiles = fileNames is ["*"] && userMessages.Any(message =>
            Regex.IsMatch(message, @"\b(?:все файлы|all (?:the )?files)\b", options));
        var names = allFiles ? folderNames : fileNames.Concat(folderNames);
        if (fileNames.Length + folderNames.Length == 0 || names.Any(name => name == "*" || string.IsNullOrWhiteSpace(name) ||
            !userMessages.Any(message => Regex.IsMatch(message,
                $@"(?<![\p{{L}}\d._-]){Regex.Escape(name)}(?![\p{{L}}\d_-]|\.[\p{{L}}\d])", options))))
            throw new ArgumentException(L("Укажи точные имена файлов или папок, либо попроси взять все файлы.",
                "Specify the exact file or folder names, or request all files."));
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
