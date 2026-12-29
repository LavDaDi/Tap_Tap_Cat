using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed class AssistantFolderTransfer : IAssistantTransferEntry
{
    private sealed record TreeEntry(string RelativePath, bool IsDirectory, long Length, DateTime Modified);

    private readonly bool move;
    private readonly List<TreeEntry> tree;
    public string Source { get; }
    public string Destination { get; }

    private AssistantFolderTransfer(string source, string destination, bool move, List<TreeEntry> tree)
    {
        Source = source;
        Destination = destination;
        this.move = move;
        this.tree = tree;
    }

    internal static AssistantFolderTransfer Prepare(string sourceFolder, string name, string destinationFolder,
        bool move, CancellationToken cancellation)
    {
        AssistantFileTransfer.ValidateName(name);
        string source = Path.Combine(sourceFolder, name);
        string destination = Path.Combine(destinationFolder, name);
        if (destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(L("Нельзя поместить папку внутрь неё самой.",
                "A folder cannot be placed inside itself."));
        AssistantFileTransfer.CheckDestination(destination, source, move);
        return new(source, destination, move, ReadTree(source, cancellation));
    }

    public void VerifyUnchanged(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        AssistantFileTransfer.CheckDestination(Destination, Source, move);
        if (!tree.SequenceEqual(ReadTree(Source, cancellation)))
            throw new IOException(L($"Содержимое папки изменилось после предпросмотра: {Source}",
                $"The folder contents changed after preview: {Source}"));
    }

    public async Task ExecuteAsync(CancellationToken cancellation)
    {
        VerifyUnchanged(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (move)
        {
            Directory.Move(Source, Destination);
            return;
        }

        string staging = Path.Combine(Path.GetDirectoryName(Destination)!, $".taptapcat-{Guid.NewGuid():N}.tmp");
        AssistantFileTransfer.CheckDestination(staging, Source, move: false);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var entry in tree)
            {
                cancellation.ThrowIfCancellationRequested();
                string destination = Path.Combine(staging, entry.RelativePath);
                if (entry.IsDirectory)
                    Directory.CreateDirectory(destination);
                else
                {
                    var file = new AssistantFileTransfer(Path.Combine(Source, entry.RelativePath), destination,
                        Move: false, entry.Length, entry.Modified);
                    await file.ExecuteAsync(cancellation);
                }
            }
            foreach (var entry in tree.AsEnumerable().Reverse().Where(entry => entry.IsDirectory))
                Directory.SetLastWriteTimeUtc(Path.Combine(staging, entry.RelativePath), entry.Modified);
            VerifyUnchanged(cancellation);
            cancellation.ThrowIfCancellationRequested();
            Directory.Move(staging, Destination);
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    private static List<TreeEntry> ReadTree(string source, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        EditableFile.RejectReparsePoints(source);
        if (!Directory.Exists(source))
            throw new IOException(L($"Исходный путь не является папкой: {source}", $"The source is not a folder: {source}"));

        var directories = new Queue<DirectoryInfo>();
        directories.Enqueue(new DirectoryInfo(source));
        var result = new List<TreeEntry>();
        while (directories.TryDequeue(out var directory))
        {
            cancellation.ThrowIfCancellationRequested();
            EditableFile.RejectReparsePoints(directory.FullName);
            result.Add(new(Path.GetRelativePath(source, directory.FullName), true, 0, directory.LastWriteTimeUtc));
            foreach (var entry in directory.EnumerateFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(L($"Папка содержит ссылку или точку подключения: {entry.FullName}",
                        $"The folder contains a link or mount point: {entry.FullName}"));
                if (entry is DirectoryInfo subdirectory)
                    directories.Enqueue(subdirectory);
                else if (entry is FileInfo file)
                    result.Add(new(Path.GetRelativePath(source, file.FullName), false, file.Length, file.LastWriteTimeUtc));
            }
        }
        return result;
    }
}
