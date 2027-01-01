using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

internal sealed record RecordedTransferFile(string Id, string? Original, string Current, FileMoveIdentity Identity);
internal sealed record TransferObservations(string SubjectPath, RecordedTransferFile[] Files);
internal sealed record RecordedFilePlacement(RecordedTransferFile File, string Folder);

public partial class AssistantWindow
{
    private static readonly ModelTool PlaceRecordedFiles = ModelTool.Create("place_recorded_files",
        "Move or copy verified files from their current locations to the requested folder. " +
        "Use the journal IDs. Use 'original' for the original location of each file, 'same_destination' for a reference " +
        "to the last destination, or a supported folder reference such as downloads or project/docs. " +
        "When asked for two files directly in Downloads use downloads, even if a recent step put them in a subfolder or in the project.",
        ("file_ids", "string[]"), ("destination_folder", "string"), ("operation", "string"));

    private static RecordedTransferFile[] RecentRecordedFiles(AssistantJob job)
    {
        var records = RelevantTransfers(job).Where(receipt => receipt.Move)
            .Select(receipt => receipt.Effects.Where(effect => !effect.IsFolder && effect.Identity is not null).ToArray())
            .ToArray();
        var latest = records.LastOrDefault(effects =>
            effects.Any(effect => effect.State is TransferEffectState.Applied or TransferEffectState.Returned));
        var focus = (latest ?? []).Where(effect => effect.State is TransferEffectState.Applied or TransferEffectState.Returned)
            .Select(effect => effect.Identity!).ToHashSet();
        var traces = records.SelectMany(effects => effects).GroupBy(effect => effect.Identity!).ToArray();
        var family = traces.Where(trace => focus.Contains(trace.Key)).SelectMany(trace => trace)
            .SelectMany(effect => new[] { Path.ChangeExtension(effect.Source, null), Path.ChangeExtension(effect.Destination, null) })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recorded = traces.Reverse()
            .Where(trace => focus.Contains(trace.Key) || focus.Count == 1 && trace.Any(effect =>
                family.Contains(Path.ChangeExtension(effect.Source, null)) ||
                family.Contains(Path.ChangeExtension(effect.Destination, null))))
            .Select(trace => (Trace: trace, Effect: trace.Last()))
            .Where(item => item.Effect.State is TransferEffectState.Applied or TransferEffectState.Returned)
            .Select(item => new RecordedTransferFile(item.Effect.Id, item.Trace.First().Source,
                item.Effect.State == TransferEffectState.Returned ? item.Effect.Source : item.Effect.Destination, item.Trace.Key))
            .ToArray();
        var subject = RelatedTransferSubject(job);
        if (subject is null || job.ObservedTransferFiles is not { } observations ||
            !observations.SubjectPath.Equals(Path.ChangeExtension(subject.Destination, null), StringComparison.OrdinalIgnoreCase))
            return recorded.Take(40).ToArray();

        var trackedIds = traces.Select(trace => trace.Key).ToHashSet();
        var observed = observations.Files.Where(file => !trackedIds.Contains(file.Identity) &&
            !recorded.Any(item => item.Current.Equals(file.Current, StringComparison.OrdinalIgnoreCase)));
        return recorded.Concat(observed).Take(40).ToArray();
    }

    private async Task RefreshTransferObservationsAsync(AssistantJob job, CancellationToken cancellation,
        string[]? inspectedPaths = null)
    {
        var subject = RelatedTransferSubject(job);
        if (subject is null)
        {
            job.ObservedTransferFiles = null;
            return;
        }
        string subjectPath = Path.ChangeExtension(subject.Destination, null);
        string folder = Path.GetDirectoryName(subject.Destination)!;
        var previous = job.ObservedTransferFiles is { } saved &&
            saved.SubjectPath.Equals(subjectPath, StringComparison.OrdinalIgnoreCase) ? saved.Files : [];
        var confirmed = await Task.Run(() =>
        {
            var paths = previous.Select(file => file.Current).Concat(inspectedPaths ?? []);
            foreach (string directory in new[] { folder, Path.GetDirectoryName(subject.Source)! }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(directory))
                    continue;
                try
                {
                    paths = paths.Concat(FindTransferVariants(directory, Path.GetFileName(subject.Destination), cancellation)
                        .Select(item => Path.Combine(directory, item.Name)).ToArray());
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(path =>
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    if (!File.Exists(path) || !Path.GetFileNameWithoutExtension(path)
                        .Equals(Path.GetFileName(subjectPath), StringComparison.OrdinalIgnoreCase))
                        return null;
                    var identity = FileMoveIdentity.Read(path);
                    return previous.FirstOrDefault(file => file.Identity == identity &&
                        file.Current.Equals(path, StringComparison.OrdinalIgnoreCase)) ??
                        new RecordedTransferFile(Guid.NewGuid().ToString("N"), null, path, identity);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
            }).OfType<RecordedTransferFile>()
              .OrderByDescending(file => string.Equals(Path.GetDirectoryName(file.Current), folder, StringComparison.OrdinalIgnoreCase))
              .DistinctBy(file => Path.GetFileName(file.Current), StringComparer.OrdinalIgnoreCase).Take(40).ToArray();
        }, cancellation);
        job.ObservedTransferFiles = new(subjectPath, confirmed);
    }

    private static RecordedTransferFile[] SelectRecordedFiles(RecordedTransferFile[] recent, string[] ids,
        string[] userMessages, int minimum)
    {
        var selected = recent.Where(effect => ids.Contains(effect.Id, StringComparer.Ordinal)).ToArray();
        bool named = selected.All(file => IsExplicitTransferItem(Path.GetFileName(file.Current), userMessages));
        if (selected.Length < minimum || selected.Length != ids.Length ||
            selected.Length > 1 && !named && !ExplicitTransferBulk(userMessages) &&
            !(selected.Length == recent.Length && selected.Length == 2))
            throw new ArgumentException(L("Уточни, какие файлы нужно перенести.", "Which files should I transfer?"));
        return selected;
    }

    private async Task ExecuteRecordedPlacementAsync(AssistantJob job, ToolCall call, RecordedTransferFile[] selected,
        string folderRef, string[] userMessages, bool move, bool group, string newFolder, CancellationToken cancellation)
    {
        string? commonTarget = folderRef.Trim().ToLowerInvariant() switch
        {
            "original" => null,
            "same_destination" when LastActiveTransfer(job) is { } last => Path.GetDirectoryName(last.Effects[0].Destination),
            _ => ResolveTransferFolder(folderRef, job, userMessages, allowNewProjectFolder: true)
        };
        string? namedFolder = NamedTransferDestination(userMessages);
        if (commonTarget is null && selected.Any(file => file.Original is null))
        {
            commonTarget = namedFolder ?? throw new ArgumentException(L("Один из файлов уже был найден на месте. Укажи папку назначения.",
                "One of the files was already present when found. Specify the destination folder."));
        }
        var placements = selected.Select(file => new RecordedFilePlacement(file, commonTarget ?? Path.GetDirectoryName(file.Original)!)).ToArray();
        var distinctFolders = placements.Select(placement => placement.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (namedFolder is not null && distinctFolders.Any(folder => !string.Equals(
                Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(namedFolder), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(L($"В запросе указана папка «{namedFolder}». Используй её как назначение.",
                $"The request specifies “{namedFolder}”. Use that destination."));
        string? createFolder = null;
        if (group)
        {
            if (distinctFolders.Length != 1)
                throw new ArgumentException(L("Укажи одну папку назначения для всей группы.",
                    "Specify one destination folder for the group."));
            string name = newFolder.Trim();
            if (name.Length == 0)
            {
                var stems = selected.Select(file => Path.GetFileNameWithoutExtension(file.Current))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                name = stems.Length == 1 ? stems[0] : L("Файлы из поручения", "Task files");
            }
            AssistantFileTransfer.ValidateName(name);
            string groupFolder = Path.Combine(distinctFolders[0], name);
            createFolder = groupFolder;
            placements = placements.Select(placement => placement with { Folder = groupFolder }).ToArray();
        }
        else if (distinctFolders.Length == 1 && !Directory.Exists(distinctFolders[0]))
            createFolder = distinctFolders[0];

        var pending = placements.Where(placement => !string.Equals(Path.GetDirectoryName(placement.File.Current),
            placement.Folder, StringComparison.OrdinalIgnoreCase)).ToArray();
        string[] goalItems = selected.Select(file => Path.GetFileName(file.Current)).ToArray();
        TransferRequirements.From(userMessages).Verify(goalItems, createFolder is not null);
        var inPlace = placements.Except(pending).ToArray();
        await Task.Run(() =>
        {
            foreach (var item in inPlace)
                if (!item.File.Identity.Matches(item.File.Current))
                    throw new IOException(L($"Не удалось подтвердить путь: {item.File.Current}",
                        $"Could not verify the file at {item.File.Current}."));
        }, cancellation);
        if (pending.Length == 0)
        {
            job.FileTransferStart = null;
            job.TransferSearch = null;
            job.RestoreFileLayout = false;
            ReturnMessage(job, JobStatus.Done, L("Файлы уже находятся в месте назначения.",
                "The files are already at the requested destination."), selected.Select(file => file.Current).ToArray());
            return;
        }

        var emptyFolderCandidates = job.RestoreFileLayout && move
            ? RelevantTransfers(job).Where(receipt => receipt.CreatedFolder is not null && receipt.CreatedFolderUtc.HasValue &&
                pending.Any(placement => string.Equals(receipt.CreatedFolder, Path.GetDirectoryName(placement.File.Current),
                    StringComparison.OrdinalIgnoreCase)))
                .Select(receipt => (Path: receipt.CreatedFolder!, Created: receipt.CreatedFolderUtc!.Value)).Distinct().ToArray()
            : [];
        await ExecuteTransferAsync(job, call, createFolder ?? pending[0].Folder, move, cancellation,
            () => AssistantFileTransferBatch.PrepareRecorded(pending, move, createFolder, cancellation),
            emptyFolderCandidates.Length == 0 ? null : () => RemoveRestoredEmptyFolders(emptyFolderCandidates), goalItems);
    }

    private static string RemoveRestoredEmptyFolders((string Path, DateTime Created)[] folders)
    {
        int removed = 0;
        foreach (var folder in folders)
        {
            try
            {
                EditableFile.RejectReparsePoints(folder.Path);
                if (Directory.GetCreationTimeUtc(folder.Path) != folder.Created ||
                    Directory.EnumerateFileSystemEntries(folder.Path).Any())
                    continue;
                Directory.Delete(folder.Path, recursive: false);
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return removed == 0 ? "" : L($" Пустых папок из поручения убрано: {removed}.",
            $" Empty folders created by this task removed: {removed}.");
    }

    private static string? NamedTransferDestination(string[] userMessages)
    {
        string request = string.Join("\n", userMessages);
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var quoted = Regex.Matches(request,
            """\b(?:в|на|to|into)\s+["«`](?<path>(?:[a-z]:[\\/]|\\\\)[^"»`\r\n]+)["»`]""", options);
        var matches = Regex.Matches(request,
            @"\b(?:в|на|to|into|in)\s+(?:папк[ауе]\s+|the\s+)?(?<location>загрузк\w*|downloads?|рабоч\w*\s+стол\w*|desktop|документ\w*|documents)\b(?!\s+(?:проекта|in the project)\b)",
            options);
        if (quoted.Count > 0 && (matches.Count == 0 || quoted[^1].Index > matches[^1].Index))
            return Path.GetFullPath(quoted[^1].Groups["path"].Value);
        if (matches.Count == 0)
            return null;
        string location = matches[^1].Groups["location"].Value.ToLowerInvariant();
        if (location.StartsWith("загруз", StringComparison.Ordinal) || location.StartsWith("download", StringComparison.Ordinal))
            return AssistantFileTransfer.DownloadsFolder();
        if (location.StartsWith("рабоч", StringComparison.Ordinal) || location == "desktop")
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
