using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record TransferDetailRow(string Name, bool IsFolder, int Depth, bool IsEmpty = false)
{
    [JsonIgnore]
    public double Indent => Math.Min(Depth, 8) * 11;
    [JsonIgnore]
    public string EmptyLabel => IsEmpty ? L("Пусто", "Empty") : "";
}

internal sealed record TransferDetails(int RequestIndex, bool Move, int Count, string Source, string Destination,
    string DestinationFolder, TransferDetailRow[] Rows, int Omitted);

internal interface IAssistantTransferEntry
{
    string Source { get; }
    string Destination { get; }
    void VerifyUnchanged(CancellationToken cancellation);
    Task ExecuteAsync(CancellationToken cancellation);
}

internal sealed record AssistantFileTransfer(string Source, string Destination, bool Move, long Length, DateTime Modified,
    FileMoveIdentity? ExpectedIdentity = null)
    : IAssistantTransferEntry
{
    internal static AssistantFileTransfer Prepare(string sourceFolder, string fileName, string destinationFolder, bool move,
        bool newDestinationFolder = false)
    {
        ValidateName(fileName);
        string source = Path.Combine(sourceFolder, fileName);
        string destination = Path.Combine(destinationFolder, fileName);
        var sourceInfo = new FileInfo(source);
        EditableFile.RejectReparsePoints(source);
        if ((sourceInfo.Attributes & FileAttributes.Directory) != 0)
            throw new IOException(L("Указанный путь ведёт к папке.", "The source is a folder."));
        if (!newDestinationFolder)
            CheckDestination(destination, source, move);
        return new(source, destination, move, sourceInfo.Length, sourceInfo.LastWriteTimeUtc);
    }

    public void VerifyUnchanged(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        CheckDestination(Destination, Source, Move);
        VerifySource();
    }

    internal void VerifySource()
    {
        EditableFile.RejectReparsePoints(Source);
        var current = new FileInfo(Source);
        if ((current.Attributes & FileAttributes.Directory) != 0 || current.Length != Length || current.LastWriteTimeUtc != Modified ||
            ExpectedIdentity is not null && !ExpectedIdentity.Matches(Source))
            throw SourceChanged();
    }

    public async Task ExecuteAsync(CancellationToken cancellation)
    {
        VerifyUnchanged(cancellation);
        if (Move)
        {
            File.Move(Source, Destination);
            return;
        }

        string pending = Path.Combine(Path.GetDirectoryName(Destination)!, $".taptapcat-{Guid.NewGuid():N}.tmp");
        using var source = new FileStream(Source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (source.Length != Length || File.GetLastWriteTimeUtc(source.SafeFileHandle) != Modified)
            throw SourceChanged();
        var staging = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        try
        {
            await using (staging)
                await source.CopyToAsync(staging, cancellation);
            cancellation.ThrowIfCancellationRequested();
            File.SetLastWriteTimeUtc(pending, Modified);
            CheckDestination(Destination, Source, move: false);
            File.Move(pending, Destination);
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
        }
    }

    private IOException SourceChanged() => new(L($"Исходный файл изменился после предпросмотра: {Source}",
        $"The source file changed after preview: {Source}"));

    internal static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim() != name || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException(L($"Недопустимое имя файла или папки: {name}", $"Invalid file or folder name: {name}"));
    }

    internal static void CheckDestination(string destination, string source, bool move)
    {
        EditableFile.RejectReparsePoints(Path.GetDirectoryName(destination)!);
        if (AssistantProject.ExistingAttributes(destination) is not null)
            throw new IOException(L($"В папке назначения уже есть такой путь: {destination}",
                $"The destination already exists: {destination}"));
        if (move && !string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException(L("Перенос между дисками недоступен. Можно использовать копирование.",
                "Moving between drives is unavailable. You can copy instead."));
    }

    internal static string DownloadsFolder()
    {
        var folder = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(folder, 0, IntPtr.Zero, out IntPtr path);
        try { return result == 0 ? Marshal.PtrToStringUni(path) ?? "" : ""; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
}

internal sealed class AssistantFileTransferBatch
{
    private readonly IAssistantTransferEntry[] entries;
    private readonly bool move;
    private readonly string? newFolder;
    private int FileCount { get; }
    private int FolderCount => Count - FileCount;
    internal int Count => entries.Length;
    internal bool CreatesFolder => newFolder is not null;
    internal string[] ItemNames => entries.Select(entry => Path.GetFileName(entry.Source)).ToArray();
    internal TransferReceipt CreateReceipt(int requestIndex) => new(requestIndex, move,
        entries.Select(entry => new TransferEffect(Guid.NewGuid().ToString("N"),
            entry.Source, entry.Destination, entry is AssistantFolderTransfer)).ToArray(), newFolder);

    private AssistantFileTransferBatch(IAssistantTransferEntry[] entries, int fileCount, bool move, string? newFolder)
    {
        this.entries = entries;
        this.move = move;
        this.newFolder = newFolder;
        FileCount = fileCount;
    }

    internal string Scope => (FileCount, FolderCount) switch
    {
        (0, _) => L($"Папок целиком: {FolderCount}", $"Whole folders: {FolderCount}"),
        (_, 0) => L($"Файлов: {FileCount}", $"Files: {FileCount}"),
        _ => L($"Отдельных файлов: {FileCount} · Папок целиком: {FolderCount}",
            $"Individual files: {FileCount} · Whole folders: {FolderCount}")
    };

    internal string Review => $"{(move ? L("Перенести", "Move") : L("Скопировать", "Copy"))} · {Scope}\n" +
        (newFolder is null ? "" : L($"Создать папку: {newFolder}\n\n", $"Create folder: {newFolder}\n\n")) +
        string.Join("\n\n", entries.Select(entry => $"{entry.Source}\n→ {entry.Destination}"));

    internal static AssistantFileTransferBatch Prepare(string source, IReadOnlyList<string> fileNames,
        IReadOnlyList<string> folderNames, string destination, bool move, CancellationToken cancellation, bool createDestination = false)
    {
        EditableFile.RejectReparsePoints(source);
        if (createDestination)
        {
            if (folderNames.Count != 0)
                throw new ArgumentException("Only files can be grouped into a new transfer folder.");
            AssistantFileTransfer.CheckDestination(FirstMissingFolder(destination), source, move);
        }
        else
            EditableFile.RejectReparsePoints(destination);
        var names = fileNames is ["*"]
            ? Directory.EnumerateFiles(source).Select(path => Path.GetFileName(path))
            : fileNames;
        var entries = new List<IAssistantTransferEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!seen.Add(name))
                throw DuplicateName(name);
            entries.Add(AssistantFileTransfer.Prepare(source, name, destination, move, createDestination));
        }
        int fileCount = entries.Count;
        foreach (string name in folderNames)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!seen.Add(name))
                throw DuplicateName(name);
            entries.Add(AssistantFolderTransfer.Prepare(source, name, destination, move, cancellation));
        }
        if (entries.Count == 0)
            throw new IOException(L("В исходной папке нет файлов для операции.", "There are no files to transfer."));
        return new(entries.ToArray(), fileCount, move, createDestination ? destination : null);
    }

    internal static AssistantFileTransferBatch PrepareRecorded(RecordedFilePlacement[] placements, bool move,
        string? newFolder, CancellationToken cancellation)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<IAssistantTransferEntry>();
        foreach (var placement in placements)
        {
            cancellation.ThrowIfCancellationRequested();
            var file = placement.File;
            if (!file.Identity.Matches(file.Current))
                throw new IOException(L($"Файл изменился или больше не находится по сохранённому пути: {file.Current}",
                    $"The file changed or is no longer at the recorded location: {file.Current}"));
            if (newFolder is not null)
                AssistantFileTransfer.CheckDestination(FirstMissingFolder(newFolder), file.Current, move);
            var prepared = AssistantFileTransfer.Prepare(Path.GetDirectoryName(file.Current)!, Path.GetFileName(file.Current),
                placement.Folder, move, newFolder is not null) with { ExpectedIdentity = file.Identity };
            if (!targets.Add(prepared.Destination))
                throw DuplicateName(Path.GetFileName(file.Current));
            entries.Add(prepared);
        }
        return new(entries.ToArray(), entries.Count, move, newFolder);
    }

    private static IOException DuplicateName(string name) =>
        new(L($"Имя повторяется: {name}", $"Duplicate name: {name}"));

    private static string FirstMissingFolder(string destination)
    {
        string folder = destination;
        while (Path.GetDirectoryName(folder) is { } parent && AssistantProject.ExistingAttributes(parent) is null)
            folder = parent;
        return folder;
    }

    internal async Task<(int Completed, Exception? Error)> ExecuteAsync(CancellationToken cancellation,
        Func<int, FileMoveIdentity?, Task>? before = null, Func<int, Task>? after = null,
        Func<string, Task>? folderCreated = null)
    {
        int completed = 0;
        try
        {
            if (newFolder is not null)
            {
                foreach (var file in entries.Cast<AssistantFileTransfer>())
                {
                    cancellation.ThrowIfCancellationRequested();
                    file.VerifySource();
                }
                string firstMissing = FirstMissingFolder(newFolder);
                AssistantFileTransfer.CheckDestination(firstMissing, entries[0].Source, move);
                string staging = Path.Combine(Path.GetDirectoryName(firstMissing)!, $".taptapcat-{Guid.NewGuid():N}.tmp");
                Directory.CreateDirectory(staging);
                try
                {
                    if (firstMissing != newFolder)
                        Directory.CreateDirectory(Path.Combine(staging, Path.GetRelativePath(firstMissing, newFolder)));
                    cancellation.ThrowIfCancellationRequested();
                    Directory.Move(staging, firstMissing);
                }
                catch
                {
                    Directory.Delete(staging, recursive: firstMissing != newFolder);
                    throw;
                }
                if (folderCreated is not null)
                    await folderCreated(newFolder);
            }
            // Recheck the entire preview before making the first change.
            foreach (var entry in entries)
                entry.VerifyUnchanged(cancellation);
            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (move && entry is AssistantFileTransfer file && before is not null)
                {
                    using var handle = File.OpenHandle(file.Source, FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete);
                    await before(completed, FileMoveIdentity.Read(handle));
                    await entry.ExecuteAsync(cancellation);
                }
                else
                {
                    if (before is not null)
                        await before(completed, null);
                    await entry.ExecuteAsync(cancellation);
                }
                if (after is not null)
                    await after(completed);
                completed++;
            }
            return (completed, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return (completed, error);
        }
    }

    internal TransferDetails Describe(int requestIndex, string destinationFolder)
    {
        const int displayLimit = 160;
        var rows = new List<TransferDetailRow>();
        int total = entries.Length;
        foreach (var entry in entries)
        {
            if (entry is AssistantFolderTransfer folder)
            {
                total += folder.DescendantCount;
                if (rows.Count < displayLimit)
                    rows.AddRange(folder.DescribeTree().Take(displayLimit - rows.Count));
            }
            else if (rows.Count < displayLimit)
                rows.Add(new(Path.GetFileName(entry.Source), false, 0));
        }
        return new(requestIndex, move, Count, entries[0].Source, entries[0].Destination,
            destinationFolder, rows.ToArray(), total - rows.Count);
    }
}
