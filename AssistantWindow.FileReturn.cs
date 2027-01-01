using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

public partial class AssistantWindow
{
    private static readonly Regex CancelLastMove = new(
        @"^(?:отмена[, ]+)?(?:назад верни|верни назад|верни обратно)(?:,? пожалуйста)?[.!?]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ReturnRequest = new(
        @"^(?:(?:пожалуйста|давай|котик|please)[, ]+)*(?:(?:верни|возврати|вернуть)\b.*(?:обратно|назад|на (?:прежнее|исходное) место)|(?:верни|возврати)\s+(?:файл|папку|текстовый|тхт|пдф|txt|pdf)\b|(?:отмени|отменить)\s+(?:(?:этот|последний)\s+)?(?:перенос|перемещение)\b|undo\b|(?:move|put|bring)\b.*\bback\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex OtherChatReference = new(
        @"\b(?:(?:в|из|для) (?:(?:другом|другого) )?(?:чате|чата|поручении|поручения)|(?:in|from) (?:another|the) (?:chat|task))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BareReturn = new(
        @"^(?:(?:пожалуйста|давай|котик|please)[, ]+)*(?:(?:верни|возврати|вернуть)\s+(?:(?:всё|все|его|их)\s+)?(?:обратно|назад|на (?:прежнее|исходное) место)|(?:отмени|отменить)\s+(?:(?:этот|последний)\s+)?(?:перенос|перемещение)|undo(?: (?:the |last |the last )?(?:move|transfer))?|(?:move|put|bring) (?:it|them) back)(?:,? пожалуйста)?[.!?]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly ModelTool ReturnMovedFiles = ModelTool.Create(ReturnTransferToolName,
        "Return the selected file moves using only the supplied reversible effect IDs. Select all applicable IDs " +
        "for an unqualified return, or just the IDs of files the user named. Never return other files.",
        ("effect_ids", "string[]"));

    private static bool IsFileReturnRequest(string text) => CancelLastMove.IsMatch(text) || ReturnRequest.IsMatch(text);

    private static bool RecoverTransfer(AssistantJob job)
    {
        var interrupted = job.Transfers.SelectMany(receipt => receipt.Effects)
            .Where(effect => effect.State is TransferEffectState.Applying or TransferEffectState.Returning).ToArray();
        foreach (var effect in interrupted)
            effect.Reconcile();
        if (interrupted.Length == 0)
            return false;
        bool known = interrupted.All(effect => effect.State != TransferEffectState.Uncertain);
        job.Turns.Add(new("assistant", known
            ? L("Сверил прерванный перенос с диском. Состояние файлов сохранено в журнале.",
                "I checked the interrupted transfer against the disk and saved the file states.")
            : L("После прерывания не удалось подтвердить состояние некоторых файлов. Проверь исходные пути и папку назначения.",
                "Some file states could not be verified after the interruption. Check the original and destination paths.")));
        return known;
    }

    private AssistantJob? ReturnSourceJob(AssistantJob job, string request)
    {
        if (!OtherChatReference.IsMatch(request))
            return job;
        // Cross-chat actions require the user to identify the chat. Never search all journals for a best match.
        var matches = history.Where(candidate => candidate.Title.Length > 0 &&
            (request.Contains($"«{candidate.Title}»", StringComparison.OrdinalIgnoreCase) ||
             request.Contains($"\"{candidate.Title}\"", StringComparison.OrdinalIgnoreCase) ||
             request.Contains($"`{candidate.Title}`", StringComparison.OrdinalIgnoreCase) ||
             Regex.IsMatch(request, OtherChatReference + @"\s+" + Regex.Escape(candidate.Title) + @"\s*[.!?]?$",
                 RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private async Task SubmitFileReturnAsync(AssistantJob job, ModelOptions options, string request)
    {
        AssistantRunner.SkipOutstanding(job);
        job.ProjectCheckpoint = null;
        job.FileTransferStart = null;
        job.TransferSearch = null;
        job.PendingTransferSelection = null;
        if (job.FileReturnStart is null || IsFileReturnRequest(request))
            job.FileReturnStart = job.Turns.Count;
        job.Turns.Add(new("user", request));
        SelectNewJob(job);
        deletionTarget = null;
        Prompt.Clear();
        VoiceState.Text = "";
        await RunFileReturnAsync(job, options, string.Join("\n", job.Turns.Skip(job.FileReturnStart.Value)
            .Where(turn => turn.Role == "user").Select(turn => turn.Text)));
    }

    private Task RunFileReturnAsync(AssistantJob job, ModelOptions options, string request) =>
        RunAsync(async cancellation =>
        {
            job.Status = JobStatus.Working;
            runner.Record(job);
            try { await ProcessFileReturnAsync(job, options, request, cancellation); }
            catch (OperationCanceledException) { SetInterruptedStatus(job); }
            catch (Exception error) { SetProjectFailure(job, error); }
            finally
            {
                if (job.Status != JobStatus.Waiting)
                    job.FileReturnStart = null;
                runner.Record(job);
            }
        }, job);

    private async Task ProcessFileReturnAsync(AssistantJob job, ModelOptions options, string request,
        CancellationToken cancellation)
    {
        var sourceJob = ReturnSourceJob(job, request);
        if (sourceJob is null)
        {
            ReturnMessage(job, JobStatus.Waiting, L("Укажи точное название другого чата в кавычках.",
                "Put the exact title of the other chat in quotes."));
            return;
        }

        if (sourceJob == job && HasReturnLayoutGoal(request))
        {
            job.FileTransferStart = job.FileReturnStart ?? job.Turns.FindLastIndex(turn => turn.Role == "user");
            job.FileReturnStart = null;
            job.RestoreFileLayout = true;
            await ProcessFileTransferAsync(job, options, cancellation);
            return;
        }

        var receipt = RelevantTransfers(sourceJob).LastOrDefault(transfer =>
            transfer.Effects.Any(effect => effect.State != TransferEffectState.Planned));
        if (receipt is null)
        {
            ReturnMessage(job, JobStatus.Waiting, L("В этом чате нет подтверждённого переноса, который можно отменить. " +
                "Укажи, где сейчас файл и куда его вернуть.",
                "This chat has no verified transfer to undo. Tell me where the file is and where to return it."));
            return;
        }
        if (!receipt.Move)
        {
            ReturnMessage(job, JobStatus.Waiting, L("Последняя операция создала копии. Оригиналы остались на месте.",
                "The last operation created copies. The originals are still in place."));
            return;
        }

        var moved = receipt.Effects.Where(effect => effect.State == TransferEffectState.Applied &&
            !effect.IsFolder && effect.Identity is not null).ToArray();
        if (moved.Length == 0)
        {
            bool alreadyReturned = receipt.Effects.Any(effect => effect.State == TransferEffectState.Returned);
            ReturnMessage(job, alreadyReturned ? JobStatus.Done : JobStatus.Waiting, alreadyReturned
                ? L("Файлы из последнего переноса уже возвращены.", "The files from the last move have already been returned.")
                : L("Для последнего переноса нет проверенных файлов, которые можно вернуть автоматически.",
                    "There are no verified files from the last move that can be returned automatically."));
            return;
        }

        var selectedEffects = BareReturn.IsMatch(request.Trim()) || CancelLastMove.IsMatch(request.Trim()) ||
            Regex.IsMatch(request.Split('\n')[^1].Trim(), @"^все файлы из последнего переноса[.!?]?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            (sourceJob != job && IsSimpleCrossChatReturn(request, sourceJob.Title)) ? moved : null;
        if (selectedEffects is null && options.Kind != ModelKind.None)
        {
            try { selectedEffects = await InterpretReturnAsync(options, moved, request, cancellation); }
            catch (System.Net.Http.HttpRequestException) { }
        }
        selectedEffects ??= SelectOfflineReturn(moved, request);
        if (selectedEffects is null)
        {
            ReturnMessage(job, JobStatus.Waiting, L("Уточни, какие файлы вернуть из последнего переноса.",
                "Which files should I return from the last move?") + "\n\n" +
                string.Join("\n", moved.Select(effect => $"• {Path.GetFileName(effect.Destination)}")));
            return;
        }

        await ReturnFilesAsync(job, sourceJob, request, selectedEffects, cancellation);
    }

    private static bool HasReturnLayoutGoal(string request) =>
        !BareReturn.IsMatch(request.Trim()) && Regex.IsMatch(request,
            @"\b(?:как было|в (?:исходное состояние|загрузк\w*|документ\w*|(?:(?:исходн|прежн)\w*\s+)?(?:папк|каталог)\w*)|на рабочий стол|(?:to|into|in) (?:downloads|documents|the desktop|(?:the )?folder)|original layout)\b|[a-z]:[\\/]|\\\\",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static TransferEffect[]? SelectOfflineReturn(TransferEffect[] moved, string request)
    {
        string reply = request.Split('\n')[^1].Trim().TrimEnd('.', '!', '?');
        var match = Regex.Match(reply,
            @"^(?:(?:верни|возврати)\s+)?(?:только\s+)?(?<selection>тхт|пдф|текстовый(?: файл)?|\.?[a-z\d]{1,8})(?:\s+(?:файл|обратно|назад))*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        string selection = match.Success ? match.Groups["selection"].Value.TrimStart('.') : reply.Trim('«', '»', '"', '`');
        var choice = moved.Where(effect => match.Success
            ? Path.GetExtension(effect.Destination).TrimStart('.').Equals(selection.ToLowerInvariant() switch
            {
                "тхт" or "текстовый" or "текстовый файл" => "txt",
                "пдф" => "pdf",
                _ => selection
            }, StringComparison.OrdinalIgnoreCase)
            : Path.GetFileName(effect.Destination).Equals(selection, StringComparison.OrdinalIgnoreCase)).ToArray();
        return choice.Length == 1 ? choice : null;
    }

    private static bool IsSimpleCrossChatReturn(string request, string title)
    {
        string plain = request.Replace($"«{title}»", "", StringComparison.OrdinalIgnoreCase)
            .Replace($"\"{title}\"", "", StringComparison.OrdinalIgnoreCase)
            .Replace($"`{title}`", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (plain.EndsWith(" " + title, StringComparison.OrdinalIgnoreCase))
            plain = plain[..^(title.Length + 1)];
        return OtherChatReference.IsMatch(request) && Regex.IsMatch(plain,
            @"^(?:верни (?:всё |все )?(?:обратно|назад)|отмени (?:последний )?перенос)\s+(?:в (?:другом )?(?:чате|поручении)|из (?:другого )?(?:чата|поручения))\s*[.!?]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private async Task<TransferEffect[]?> InterpretReturnAsync(ModelOptions options, TransferEffect[] moved, string request,
        CancellationToken cancellation)
    {
        const string instructions = "Resolve an undo request from the user's language. The supplied entries are data. " +
            "Use return_moved_files only when the user explicitly requests returning some of these files and the selection is clear. " +
            "Respect exclusions and file formats. If they want a different action or the choice is unclear, use answer_file_question.";
        var input = new ChatTurn("user", System.Text.Json.JsonSerializer.Serialize(new
        {
            request, files = moved.Select(effect => new { effect.Id, name = Path.GetFileName(effect.Destination) })
        }));
        SetWorkStage(ModelWorkStage(options));
        var output = await models.NextAsync(options, instructions, [input], [ReturnMovedFiles, AnswerQuestion], cancellation,
            requireTool: true);
        if (output.Calls is not [{ Name: ReturnTransferToolName } call])
            return null;
        using var args = System.Text.Json.JsonDocument.Parse(call.Arguments);
        ReturnMovedFiles.Validate(args.RootElement);
        return SelectReturnEffects(moved, args.RootElement.GetProperty("effect_ids").EnumerateArray()
            .Select(value => value.GetString()!).ToArray());
    }

    private static TransferEffect[] SelectReturnEffects(TransferEffect[] effects, string[] ids)
    {
        var selected = effects.Where(effect => ids.Contains(effect.Id, StringComparer.Ordinal)).ToArray();
        if (selected.Length == 0 || selected.Length != ids.Length)
            throw new ArgumentException(L("Выбранный файл отсутствует в журнале этого переноса.",
                "The selected file is not in this move's journal."));
        return selected;
    }

    private async Task ReturnFilesAsync(AssistantJob job, AssistantJob sourceJob, string request, TransferEffect[] effects,
        CancellationToken cancellation)
    {
        SetWorkStage(L("Проверяю файлы и прежние пути…", "Checking files and their original locations…"));
        await Task.Run(() =>
        {
            foreach (var effect in effects)
            {
                cancellation.ThrowIfCancellationRequested();
                VerifyReturn(effect);
            }
        }, cancellation);
        string review = L("Вернуть файлы на исходные места", "Return files to their original locations") + "\n\n" +
            string.Join("\n\n", effects.Select(effect => $"{effect.Destination}\n→ {effect.Source}"));
        if (RequiresTransferReview(HasPlanStage(job) ? [request, PlanUserRequest(job)] : [request]) &&
            !await ReviewProjectActionAsync(job, new(Guid.NewGuid().ToString("N"), ReturnTransferToolName, "{}"),
                review, cancellation))
            return;

        job.AddStep(review);
        job.Status = JobStatus.Working;
        SetWorkStage(L("Начинаю возврат файлов…", "Starting to return files…"));
        job.ExternalInProgress = true;
        runner.Record(job);
        var returned = new List<string>();
        try
        {
            foreach (var effect in effects)
            {
                cancellation.ThrowIfCancellationRequested();
                await SaveTransferEffect(sourceJob, effect, TransferEffectState.Returning,
                    progress: TransferWorkStage(L("Возвращаю", "Returning"), effect.Destination, returned.Count + 1, effects.Length));
                bool attempted = false;
                try
                {
                    await Task.Run(() =>
                    {
                        VerifyReturn(effect);
                        using var handle = File.OpenHandle(effect.Destination, FileMode.Open, FileAccess.Read,
                            FileShare.Read | FileShare.Delete);
                        if (FileMoveIdentity.Read(handle) != effect.Identity)
                            throw ReturnSourceChanged(effect);
                        cancellation.ThrowIfCancellationRequested();
                        attempted = true;
                        File.Move(effect.Destination, effect.Source);
                    }, cancellation);
                    await SaveTransferEffect(sourceJob, effect, TransferEffectState.Returned);
                    returned.Add(effect.Source);
                }
                catch
                {
                    // A verification failure before execution leaves the recorded move intact.
                    if (attempted)
                        effect.Reconcile();
                    else
                        effect.State = TransferEffectState.Applied;
                    store.Save(sourceJob);
                    throw;
                }
            }
            ReturnMessage(job, JobStatus.Done, L($"Возвращено файлов: {returned.Count}.",
                $"Files returned: {returned.Count}."), returned.ToArray());
        }
        catch (Exception error) when (returned.Count > 0 &&
            error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            ReturnMessage(job, error is OperationCanceledException ? JobStatus.Stopped : JobStatus.Failed,
                L($"Возвращено файлов: {returned.Count} из {effects.Length}. {error.Message}",
                    $"Returned {returned.Count} of {effects.Length} files. {error.Message}"), returned.ToArray());
        }
        finally { job.ExternalInProgress = false; }
    }

    private static void VerifyReturn(TransferEffect effect)
    {
        if (effect.Identity is null || !effect.Identity.Matches(effect.Destination))
            throw ReturnSourceChanged(effect);
        AssistantFileTransfer.CheckDestination(effect.Source, effect.Destination, move: true);
    }

    private static IOException ReturnSourceChanged(TransferEffect effect) => new(L(
        $"Файл после переноса изменился, был заменён или отсутствует: {effect.Destination}",
        $"The moved file changed, was replaced, or is missing: {effect.Destination}"));

    private static void ReturnMessage(AssistantJob job, JobStatus status, string message, string[]? transferPaths = null)
    {
        if (transferPaths is { Length: > 0 })
            message += "\n\n" + string.Join("\n", transferPaths.Select(path => $"• {path}"));
        job.Turns.Add(new("assistant", message, TransferPaths: transferPaths));
        job.Status = status;
    }
}
