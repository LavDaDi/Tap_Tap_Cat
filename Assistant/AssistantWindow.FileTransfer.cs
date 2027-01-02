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

internal sealed record TransferSelection(string Destination, bool Move, bool CreateDestination, TransferSearch Search);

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
            job.PendingTransferSelection = null;
            job.RestoreFileLayout = false;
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
        if (!job.RestoreFileLayout && userMessages.Length > 1 && job.PendingTransferSelection is { } pending &&
            LocalFileTransfer.Choose(userMessages[^1], pending.Search.Candidates.Select(candidate => candidate.Name).ToArray()) is { } selected)
        {
            string chosenDestination = selected.Together
                ? Path.Combine(pending.Destination, Path.GetFileNameWithoutExtension(selected.Files[0]))
                : pending.Destination;
            await ReviewAndExecuteTransferAsync(job, new(Guid.NewGuid().ToString("N"), TransferToolName, "{}"),
                pending.Search.Source, chosenDestination, selected.Files, [], pending.Move, cancellation,
                createDestination: selected.Together || pending.CreateDestination, selectedFormat: true);
            return;
        }
        if (!job.RestoreFileLayout && userMessages.Length == 1 && LastActiveTransfer(job) is not null &&
            ReadVersionRequest(userMessages[0]) is { } extension)
        {
            SetWorkStage(L("Проверяю другой формат файла…", "Checking the other file format…"));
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
        SetWorkStage(L("Ищу файл в исходной папке…", "Looking for the file in the source folder…"));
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
            createDestination: !Directory.Exists(destination), selectedFormat: true);
    }

    private async Task ReviewAndExecuteTransferAsync(AssistantJob job, ToolCall call, string source, string destination,
        string[] fileNames, string[] folderNames, bool move, CancellationToken cancellation,
        bool createDestination = false, bool selectedFormat = false)
    {
        var userMessages = job.Turns.Skip(job.FileTransferStart ?? job.Turns.FindLastIndex(turn => turn.Role == "user"))
            .Where(turn => turn.Role == "user").Select(turn => turn.Text).ToArray();
        if (fileNames is not ["*"])
            TransferRequirements.From(userMessages).Verify([.. fileNames, .. folderNames], createDestination);
        if (!selectedFormat && folderNames.Length == 0 && fileNames is [var name] && name != "*" &&
            !IsExplicitTransferItem(name, userMessages))
        {
            var variants = await Task.Run(() => FindTransferVariants(source, name, cancellation), cancellation);
            var choice = LocalFileTransfer.Choose(userMessages.LastOrDefault(), variants.Select(item => item.Name).ToArray());
            if (variants.Length > 1 && (choice is null || !choice.Files.Contains(name, StringComparer.OrdinalIgnoreCase)))
            {
                var search = new TransferSearch(source, Path.GetFileNameWithoutExtension(name), variants);
                job.TransferSearch = search;
                job.PendingTransferSelection = new(destination, move, createDestination, search);
                ReturnMessage(job, JobStatus.Waiting, L("Нашёл несколько форматов. Какой перенести или скопировать?",
                    "I found multiple formats. Which one should I transfer?") + "\n\n" +
                    string.Join("\n", variants.Select((item, index) => $"{index + 1}. {item.Name}")));
                return;
            }
        }
        await ExecuteTransferAsync(job, call, destination, move, cancellation,
            () => AssistantFileTransferBatch.Prepare(source, fileNames, folderNames, destination, move, cancellation, createDestination));
    }

    private static TransferCandidate[] FindTransferVariants(string source, string name, CancellationToken cancellation)
    {
        AssistantFileTransfer.ValidateName(name);
        EditableFile.RejectReparsePoints(source);
        string stem = Path.GetFileNameWithoutExtension(name);
        return Directory.EnumerateFiles(source, "*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
            })
            .Select(path =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Path.GetFileName(path);
            })
            .Where(candidate => Path.GetFileNameWithoutExtension(candidate).Equals(stem, StringComparison.OrdinalIgnoreCase))
            .OrderBy(candidate => candidate, StringComparer.OrdinalIgnoreCase)
            .Take(40).Select(candidate => new TransferCandidate(Guid.NewGuid().ToString("N"), candidate, false)).ToArray();
    }

    private async Task ExecuteTransferAsync(AssistantJob job, ToolCall call, string destination, bool move,
        CancellationToken cancellation, Func<AssistantFileTransferBatch> prepare, Func<string>? afterSuccess = null,
        string[]? goalItems = null)
    {
        int requestIndex = job.Turns.FindLastIndex(turn => turn.Role == "user");
        SetWorkStage(L("Проверяю исходные файлы и назначение…", "Checking the source files and destination…"));
        var (batch, details) = await Task.Run(() =>
        {
            var prepared = prepare();
            return (prepared, prepared.Describe(requestIndex, destination));
        }, cancellation);
        var requests = job.Turns.Skip(job.FileTransferStart ?? requestIndex)
            .Where(turn => turn.Role == "user").Select(turn => turn.Text).ToArray();
        var requirements = TransferRequirements.From(requests);
        requirements.Verify(goalItems ?? batch.ItemNames, batch.CreatesFolder);
        if (NamedTransferDestination(requests) is { Length: > 0 } namedDestination &&
            !string.Equals(Path.TrimEndingDirectorySeparator(destination),
                Path.TrimEndingDirectorySeparator(namedDestination), StringComparison.OrdinalIgnoreCase) &&
            !(batch.CreatesFolder && string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(destination)),
                Path.TrimEndingDirectorySeparator(namedDestination), StringComparison.OrdinalIgnoreCase)))
            throw new TransferPlanConflictException(L($"В запросе указана папка «{namedDestination}». Используй её как назначение.",
                $"The request specifies “{namedDestination}”. Use that destination."));
        job.LastTransfer = details;
        string review = batch.Review;
        if (RequiresTransferReview(HasPlanStage(job) ? requests.Append(PlanUserRequest(job)) : requests) &&
            !await ReviewProjectActionAsync(job, call with { Name = TransferToolName }, review, cancellation))
        {
            job.FileTransferStart = null;
            job.TransferSearch = null;
            job.PendingTransferSelection = null;
            job.RestoreFileLayout = false;
            return;
        }

        cancellation.ThrowIfCancellationRequested();
        job.FileTransferStart = null;
        job.TransferSearch = null;
        job.PendingTransferSelection = null;
        job.RestoreFileLayout = false;
        var receipt = batch.CreateReceipt(requestIndex);
        job.Transfers.Add(receipt);
        job.Status = JobStatus.Working;
        SetWorkStage(batch.CreatesFolder ? L("Готовлю папку назначения…", "Preparing the destination folder…") :
            move ? L("Начинаю перенос…", "Starting the move…") : L("Начинаю копирование…", "Starting the copy…"));
        job.ExternalInProgress = true;
        job.AddStep(review);
        runner.Record(job);
        int completed;
        Exception? error;
        try
        {
            (completed, error) = await Task.Run(() => batch.ExecuteAsync(cancellation,
                (index, identity) => SaveTransferEffect(job, receipt.Effects[index], TransferEffectState.Applying, identity,
                    TransferWorkStage(move ? L("Переношу", "Moving") : L("Копирую", "Copying"),
                        receipt.Effects[index].Source, index + 1, receipt.Effects.Length)),
                index => SaveTransferEffect(job, receipt.Effects[index], TransferEffectState.Applied),
                folder =>
                {
                    var created = Directory.GetCreationTimeUtc(folder);
                    return Dispatcher.InvokeAsync(() =>
                    {
                        receipt.CreatedFolder = folder;
                        receipt.CreatedFolderUtc = created;
                        store.Save(job);
                    }).Task;
                }));
        }
        finally
        {
            job.ExternalInProgress = false;
            foreach (var effect in receipt.Effects)
                effect.Reconcile();
        }
        SetWorkStage(L("Собираю список обработанных файлов…", "Gathering the list of transferred files…"));
        string[] paths = receipt.Effects.Take(completed).Select(effect => effect.Destination).ToArray();
        if (receipt.CreatedFolder is { } folder)
            paths = [folder, .. paths];
        if (error is null)
        {
            string operation = move ? L("Перенос завершён.", "Move complete.") : L("Копирование завершено.", "Copy complete.");
            string note = afterSuccess is null ? "" : await Task.Run(afterSuccess);
            ReturnMessage(job, JobStatus.Done, $"{operation} {batch.Scope}.{note}", paths);
            return;
        }

        bool stopped = error is OperationCanceledException;
        string reason = stopped ? L("Операция остановлена.", "Transfer stopped.") : error.Message;
        string progress = L($"Обработано позиций: {completed} из {batch.Count}.", $"Items transferred: {completed} of {batch.Count}.");
        ReturnMessage(job, stopped ? JobStatus.Stopped : JobStatus.Failed, $"{reason}\n\n{progress}", paths);
    }

    private bool RequiresTransferReview(IEnumerable<string> requests) => catAccess != CatAccess.Dangerous ||
        requests.Any(request => AssistantProjectCommand.UserRequestsConfirmation(request) ||
            AssistantProjectCommand.UserRequestsFilePreview(request));

    private Task SaveTransferEffect(AssistantJob job, TransferEffect effect, TransferEffectState state,
        FileMoveIdentity? identity = null, string? progress = null) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (identity is not null)
                effect.Identity = identity;
            effect.State = state;
            store.Save(job);
            if (progress is not null)
                SetWorkStage(progress);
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
