using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

public partial class AssistantWindow
{
    private const string TransferToolName = "propose_file_transfer";
    private const string ReturnTransferToolName = "return_moved_files";
    private static readonly ModelTool ProposeFileTransfer = ModelTool.Create(TransferToolName,
        "Prepare a preview of copying or moving files and whole folders from one parent folder to another. " +
        "Put exact file names in file_names and exact folder names in folder_names. Use an empty array for an unused group. " +
        "Use [\"*\"] in file_names only if the user explicitly requests all files directly in the source folder. " +
        "For each folder use downloads, desktop, documents, project, or an exact absolute folder path supplied by the user.",
        ("operation", "string"), ("source_folder", "string"), ("file_names", "string[]"),
        ("folder_names", "string[]"), ("destination_folder", "string"));

    private static bool IsFileTransferRequest(string request) =>
        LocalFileTransfer.IsTakeRequest(request) || !IsDesktopMoveRequest(request) && Regex.IsMatch(request,
            @"^(?:(?:братан|котик|пожалуйста|please),?\s+)*(?:скопируй|скопировать|перенеси|перенести|перемести|переместить|сделай копию|можешь (?:скопировать|перенести|переместить)|copy|move|make a copy of)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        Regex.IsMatch(request, @"(?:\b(?:файл[а-я]*|папк[а-я]*|папок|каталог[а-я]*|из загрузок|files?|folders?|director(?:y|ies)|downloads)\b|\.[\p{L}\d]{1,12}\b|[a-z]:[\\/]|\\\\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private async Task SubmitFileTransferAsync(AssistantJob job, ModelOptions options, string request)
    {
        AssistantRunner.SkipOutstanding(job);
        projectPreviews.Remove(job.Id);
        filePreviews.Remove(job.Id);
        job.ProjectCheckpoint = null;
        job.FileReturnStart = null;
        if (job.FileTransferStart is null)
        {
            job.FileTransferStart = job.Turns.Count;
            job.TransferSearch = null;
        }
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
        int start = job.FileTransferStart ?? throw new InvalidOperationException("Missing transfer request.");
        var turns = job.Turns.Skip(start).Where(turn => turn.Role is "user" or "assistant").ToList();
        string[] userMessages = turns.Where(turn => turn.Role == "user").Select(turn => turn.Text).ToArray();
        if (userMessages.Length == 1 && LastActiveTransfer(job) is not null &&
            ReadVersionRequest(userMessages[0]) is { } extension)
        {
            var operation = Regex.Match(userMessages[0], @"\b(?:скопируй|перенеси|перемести)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Value.ToLowerInvariant() switch
            {
                "скопируй" => "copy",
                "перенеси" or "перемести" => "move",
                _ => "same"
            };
            await TransferRelatedFileAsync(job, extension, cancellation, operation);
            return;
        }
        var local = LocalFileTransfer.Parse(userMessages[0], job.EditProject ? job.EditablePath : null);
        if (options.Kind != ModelKind.None)
        {
            try
            {
                await ProcessModelTransferAsync(job, options, turns, userMessages, cancellation);
                return;
            }
            catch (HttpRequestException) when (local is not null && job.FileTransferStart is not null)
            {
                // The exact local workflow can also run while the model provider is unavailable.
            }
        }
        if (local is null)
        {
            ReturnMessage(job, JobStatus.Waiting, L("Для такого запроса нужна подключённая модель. Можно указать имя файла и обе папки.",
                "This request needs a connected model. You can also specify a file name and both folders."));
            return;
        }
        if (local.Destination.Length == 0)
        {
            ReturnMessage(job, JobStatus.Waiting, L("Выбери папку проекта и скажи, когда продолжить.",
                "Choose a project folder and tell me when to continue."));
            return;
        }

        string? answer = userMessages.Length > 1 ? userMessages[^1] : null;
        var candidates = await Task.Run(() => local.FindCandidates(cancellation), cancellation);
        var choice = LocalFileTransfer.Choose(answer, candidates);
        if (choice is null)
        {
            string question = candidates.Length == 0
                ? L($"Файл «{local.Name}» не найден. Уточни имя файла.", $"“{local.Name}” was not found. What is the file name?")
                : L("Какой вариант взять? Можно ответить, например, «давай тхт», «первый» или «оба в одну папку».",
                    "Which files should I use? You can say “use the TXT”, “the first one” or “both in one folder”.") +
                    "\n\n" + string.Join("\n", candidates.Select((name, i) => $"{i + 1}. {name}"));
            ReturnMessage(job, JobStatus.Waiting, question);
            return;
        }

        string destination = Path.GetFullPath(local.Destination);
        if (choice.Together)
        {
            destination = Path.Combine(destination, local.Name);
            if (AssistantProject.ExistingAttributes(destination) is not null)
                throw new IOException(L($"Папка для группы уже существует: {destination}",
                    $"The requested group folder already exists: {destination}"));
        }
        await ReviewAndExecuteTransferAsync(job, new(Guid.NewGuid().ToString("N"), TransferToolName, "{}"),
            Path.GetFullPath(local.Source), destination, choice.Files, [], local.Move, cancellation,
            createDestination: !Directory.Exists(destination));
    }

    private async Task ReviewAndExecuteTransferAsync(AssistantJob job, ToolCall call, string source, string destination,
        string[] fileNames, string[] folderNames, bool move, CancellationToken cancellation, bool createDestination = false)
    {
        int requestIndex = job.Turns.FindLastIndex(turn => turn.Role == "user");
        var (batch, details) = await Task.Run(() =>
        {
            var prepared = AssistantFileTransferBatch.Prepare(source, fileNames, folderNames, destination, move, cancellation, createDestination);
            return (prepared, prepared.Describe(requestIndex, destination));
        }, cancellation);
        job.LastTransfer = details;
        string review = batch.Review;
        var requests = job.Turns.Skip(job.FileTransferStart ?? requestIndex)
            .Where(turn => turn.Role == "user").Select(turn => turn.Text);
        if (RequiresTransferReview(requests) &&
            !await ReviewProjectActionAsync(job, call with { Name = TransferToolName }, review, cancellation))
        {
            job.FileTransferStart = null;
            job.TransferSearch = null;
            return;
        }

        cancellation.ThrowIfCancellationRequested();
        job.FileTransferStart = null;
        job.TransferSearch = null;
        var receipt = batch.CreateReceipt(requestIndex);
        job.Transfers.Add(receipt);
        job.Status = JobStatus.Working;
        workStage = move ? L("Переношу…", "Moving…") : L("Копирую…", "Copying…");
        job.ExternalInProgress = true;
        job.AddStep(review);
        runner.Record(job);
        int completed;
        Exception? error;
        try
        {
            (completed, error) = await Task.Run(() => batch.ExecuteAsync(cancellation,
                (index, identity) => SaveTransferEffect(job, receipt.Effects[index], TransferEffectState.Applying, identity),
                index => SaveTransferEffect(job, receipt.Effects[index], TransferEffectState.Applied),
                folder => Dispatcher.InvokeAsync(() =>
                {
                    receipt.CreatedFolder = folder;
                    store.Save(job);
                }).Task));
        }
        finally
        {
            job.ExternalInProgress = false;
            foreach (var effect in receipt.Effects)
                effect.Reconcile();
        }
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

    private bool RequiresTransferReview(IEnumerable<string> requests) => catAccess != CatAccess.Dangerous ||
        requests.Any(request => AssistantProjectCommand.UserRequestsConfirmation(request) ||
            AssistantProjectCommand.UserRequestsFilePreview(request));

    private Task SaveTransferEffect(AssistantJob job, TransferEffect effect, TransferEffectState state,
        FileMoveIdentity? identity = null) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (identity is not null)
                effect.Identity = identity;
            effect.State = state;
            store.Save(job);
        }).Task;

    private static void VerifyRequestedItems(string[] fileNames, string[] folderNames, string[] userMessages)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        bool allFiles = fileNames is ["*"] && ExplicitTransferBulk(userMessages) && userMessages.Any(message =>
            Regex.IsMatch(message, @"\b(?:все файлы|all (?:the )?files)(?=\s+(?:из|в|from|to)\b|[.!?]?$)", options));
        var names = allFiles ? folderNames : fileNames.Concat(folderNames);
        if (fileNames.Length + folderNames.Length == 0 || names.Any(name => name == "*" || string.IsNullOrWhiteSpace(name) ||
            !IsExplicitTransferItem(name, userMessages)))
            throw new ArgumentException(L("Укажи точные имена файлов или папок, либо попроси взять все файлы.",
                "Specify the exact file or folder names, or request all files."));
    }

    private static bool IsExplicitTransferItem(string name, string[] userMessages) =>
        userMessages.Any(message => Regex.IsMatch(message,
            $@"(?<![\p{{L}}\d._-]){Regex.Escape(name)}(?![\p{{L}}\d_-]|\.[\p{{L}}\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static string ResolveTransferFolder(string input, AssistantJob job, string[] userMessages,
        bool allowNewProjectFolder = false, IEnumerable<string>? explicitlyNamedItems = null)
    {
        string folder = input.Trim();
        string requested = string.Join("\n", userMessages);
        if (folder.StartsWith("project/", StringComparison.OrdinalIgnoreCase) && job is { EditProject: true, EditablePath: { } root })
        {
            var parts = folder[8..].Split(['/', '\\']);
            foreach (string part in parts)
                AssistantFileTransfer.ValidateName(part);
            string child = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
            EditableFile.RejectReparsePoints(root);
            if (Directory.Exists(child) || allowNewProjectFolder)
                return child;
        }
        const RegexOptions match = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        string? known = folder.ToLowerInvariant() switch
        {
            "downloads" when Regex.IsMatch(requested, @"загруз|downloads?", match) => AssistantFileTransfer.DownloadsFolder(),
            "desktop" when Regex.IsMatch(requested, @"рабоч\w*\s+стол|desktop", match) =>
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" when Regex.IsMatch(requested, @"документ|documents", match) =>
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "project" when job.EditProject => job.EditablePath,
            _ => null
        };
        bool UserSupplied(string path)
        {
            string value = Regex.Escape(Path.TrimEndingDirectorySeparator(path.Replace('/', '\\')));
            return Regex.IsMatch(requested.Replace('/', '\\'),
                $@"(?<![\p{{L}}\d._\\-]){value}\\?(?=$|\s*(?:[""`»]|[.!?,;](?:\s|$))|\s+(?:в|во|и|на|to|into|and|from|please)\b)",
                match);
        }
        if (known is null && (!Path.IsPathFullyQualified(folder) || !UserSupplied(folder) &&
            !(explicitlyNamedItems?.Any(name => UserSupplied(Path.Combine(folder, name))) ?? false)))
            throw new ArgumentException(L("Уточни, какую папку использовать.",
                "Specify the folder to use."));
        string path = known ?? folder;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException(L($"Папка недоступна: {folder}", $"Folder unavailable: {folder}"));
        return Path.GetFullPath(path);
    }
}
