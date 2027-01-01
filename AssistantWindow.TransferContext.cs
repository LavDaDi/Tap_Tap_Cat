using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

public partial class AssistantWindow
{
    private static readonly Regex ShortVersionRequest = new(
        @"^(?:(?:а|и|теперь|давай|тоже|ещ[ёе]|перенеси|перемести|скопируй|возьми|версию|also|the)\s+)*(?<format>\.[a-z][a-z0-9]{1,7}|txt|pdf|docx?|xlsx?|pptx?|csv|png|jpe?g|тхт|пдф|текстов(?:ый|ую|ая))(?:\s+(?:версию|вариант|файл|туда же|тоже|version|too))*[.!?]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly ModelTool TransferRelatedVersion = ModelTool.Create("transfer_related_version",
        "Transfer another extension of the last verified file subject in this chat using its recorded source and destination. " +
        "Use this for contextual requests like 'and the text version too'. Use operation 'same' by default, or 'move' or 'copy' " +
        "when the user explicitly changes the operation. Never search a whole folder by extension for such requests.",
        ("extension", "string"), ("operation", "string"));
    private static readonly ModelTool InspectRelatedVersion = ModelTool.Create("inspect_related_version",
        "Check whether a sibling format of the recent file subject exists in its original or current folder. " +
        "Use for mentions or questions about a format without an instruction to move or copy it.",
        ("extension", "string"));
    private static readonly ModelTool GroupRecordedFiles = ModelTool.Create("group_recorded_files",
        "Put selected verified recent files into a newly created folder at the requested destination. " +
        "Use their journal IDs, not old source paths. Use destination_folder 'original' when the user requests " +
        "the shared original folder. For another destination use a project path, Windows folder alias, or user-supplied path. " +
        "Use an empty new_folder to let the app name it. Use this instead of undo when the user asks to put files in a folder and take it back.",
        ("file_ids", "string[]"), ("destination_folder", "string"), ("new_folder", "string"));

    private static string? ReadVersionRequest(string request)
    {
        var match = ShortVersionRequest.Match(request.Trim());
        return match.Success ? NormalizeTransferExtension(match.Groups["format"].Value) : null;
    }

    private static string NormalizeTransferExtension(string format) => format.Trim().TrimStart('.').ToLowerInvariant() switch
    {
        "тхт" or "текстовый" or "текстовую" or "текстовая" => "txt",
        "пдф" or "пдфник" => "pdf",
        var extension => extension
    };

    private static IEnumerable<TransferReceipt> RelevantTransfers(AssistantJob job) =>
        HasPlanStage(job) ? job.Transfers.Where(receipt => receipt.RequestIndex >= job.ExecutionPlan!.GoalTurn) : job.Transfers;

    private static TransferReceipt? LastActiveTransfer(AssistantJob job) =>
        RelevantTransfers(job).LastOrDefault(receipt => receipt.Effects.Any(effect => effect.State == TransferEffectState.Applied));

    private static TransferEffect? RelatedTransferSubject(AssistantJob job)
    {
        var effects = LastActiveTransfer(job)?.Effects.Where(effect => effect.State == TransferEffectState.Applied).ToArray();
        if (effects is not { Length: > 0 } || effects.Any(effect => effect.IsFolder))
            return null;
        var first = effects[0];
        string source = Path.ChangeExtension(first.Source, null);
        string destination = Path.ChangeExtension(first.Destination, null);
        return effects.All(effect => Path.ChangeExtension(effect.Source, null).Equals(source, StringComparison.OrdinalIgnoreCase) &&
            Path.ChangeExtension(effect.Destination, null).Equals(destination, StringComparison.OrdinalIgnoreCase)) ? first : null;
    }

    private static string TransferHistoryContext(AssistantJob job)
    {
        var receipts = RelevantTransfers(job).Where(receipt => receipt.Effects.Any(effect =>
            effect.State is TransferEffectState.Applied or TransferEffectState.Returned)).TakeLast(3).ToArray();
        if (receipts.Length == 0)
            return "";
        var subject = RelatedTransferSubject(job);
        return "\nVerified transfer journal for this chat (historical data): " + JsonSerializer.Serialize(new
        {
            relatedSubject = subject is null ? null : new { subject.Source, subject.Destination },
            recentFilesForGrouping = RecentRecordedFiles(job).Select(effect => new
            {
                id = effect.Id, original = effect.Original, current = effect.Current, observed = effect.Original is null
            }),
            transfers = receipts.Select(receipt => new
            {
                operation = receipt.Move ? "move" : "copy",
                count = receipt.Effects.Length,
                entries = receipt.Effects.Where(effect => effect.State is TransferEffectState.Applied or TransferEffectState.Returned)
                    .Take(6).Select(effect => new { effect.Source, effect.Destination, returned = effect.State == TransferEffectState.Returned })
            })
        });
    }

    private async Task<ChatTurn> InspectRelatedFileAsync(AssistantJob job, string extension, CancellationToken cancellation)
    {
        extension = NormalizeTransferExtension(extension);
        var subject = RelatedTransferSubject(job);
        if (subject is null || !Regex.IsMatch(extension, @"\A[a-z][a-z\d]{1,7}\z", RegexOptions.CultureInvariant))
        {
            return new("assistant", L("Уточни, другой формат какого файла нужно проверить.",
                "Which file should I check for another format?"));
        }

        var known = RecentRecordedFiles(job).Where(file => Path.GetExtension(file.Current)
            .Equals("." + extension, StringComparison.OrdinalIgnoreCase)).Select(file => file.Current).ToArray();
        var paths = await Task.Run(() => new[] { subject.Source, subject.Destination }
            .Select(path => Path.ChangeExtension(path, extension)).Concat(known)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray(), cancellation);
        string name = Path.GetFileName(Path.ChangeExtension(subject.Source, extension));
        await RefreshTransferObservationsAsync(job, cancellation, paths);
        return new("assistant", paths.Length == 0
            ? L($"Файл «{name}» не найден ни в исходной папке, ни в папке назначения.",
                $"“{name}” was not found in either the original or destination folder.")
            : L($"Да, нашёл «{name}».", $"I found “{name}”."), TransferPaths: paths);
    }

    private async Task TransferRelatedFileAsync(AssistantJob job, string extension, CancellationToken cancellation,
        string operation = "same")
    {
        extension = NormalizeTransferExtension(extension);
        var subject = RelatedTransferSubject(job);
        if (subject is null || !Regex.IsMatch(extension, @"\A[a-z][a-z\d]{1,7}\z", RegexOptions.CultureInvariant))
        {
            ReturnMessage(job, JobStatus.Waiting, L("Уточни, другой формат какого файла нужен.",
                "Which file should I find another format of?"));
            return;
        }
        var other = RecentRecordedFiles(job).FirstOrDefault(file => Path.GetExtension(file.Current)
            .Equals("." + extension, StringComparison.OrdinalIgnoreCase));
        string source = other?.Current ?? Path.ChangeExtension(subject.Source, extension);
        string destination = Path.ChangeExtension(subject.Destination, extension);
        if (File.Exists(destination))
        {
            await RefreshTransferObservationsAsync(job, cancellation, [destination]);
            ReturnMessage(job, JobStatus.Done, L($"Файл «{Path.GetFileName(destination)}» уже находится в папке назначения.",
                $"“{Path.GetFileName(destination)}” is already in the destination folder."), [destination]);
            job.FileTransferStart = null;
            job.TransferSearch = null;
            return;
        }
        if (!File.Exists(source))
        {
            ReturnMessage(job, JobStatus.Waiting, L($"В исходной папке не найден файл «{Path.GetFileName(source)}».",
                $"“{Path.GetFileName(source)}” was not found in the original folder."));
            return;
        }

        string targetFolder = Path.GetDirectoryName(destination)!;
        bool move = operation switch
        {
            "same" => LastActiveTransfer(job)!.Move,
            "move" => true,
            "copy" => false,
            _ => throw new ArgumentException(L("Укажи копирование или перенос.", "Specify copy or move."))
        };
        var call = new ToolCall(Guid.NewGuid().ToString("N"), TransferToolName, "{}");
        if (other is not null)
            await ExecuteTransferAsync(job, call, targetFolder, move, cancellation,
                () => AssistantFileTransferBatch.PrepareRecorded([new(other, targetFolder)], move, null, cancellation));
        else
            await ReviewAndExecuteTransferAsync(job, call, Path.GetDirectoryName(source)!, targetFolder,
                [Path.GetFileName(source)], [], move, cancellation, selectedFormat: true);
    }

    private static void ShowTransferHistory(AssistantJob job)
    {
        var entries = RelevantTransfers(job).SelectMany(receipt => receipt.Effects
            .Where(effect => effect.State is TransferEffectState.Applied or TransferEffectState.Returned)
            .Select(effect => (receipt.Move, Effect: effect))).TakeLast(30).ToArray();
        ReturnMessage(job, HasPlanStage(job) ? JobStatus.Waiting : JobStatus.Done, entries.Length == 0
            ? L("В журнале этого чата пока нет подтверждённых переносов или копирований.",
                "This chat has no verified moves or copies in its journal yet.")
            : string.Join("\n\n", entries.Select(entry =>
                $"{(entry.Effect.State == TransferEffectState.Returned ? L("Возвращён", "Returned") :
                    entry.Move ? L("Перенесён", "Moved") : L("Скопирован", "Copied"))}\n" +
                $"{entry.Effect.Source}\n→ {entry.Effect.Destination}")));
    }
}
