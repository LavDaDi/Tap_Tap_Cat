using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record AssistantFileTransfer(string Source, string Destination, bool Move, long Length, DateTime Modified)
{
    internal string Review => $"{(Move ? L("Перенести файл", "Move file") : L("Скопировать файл", "Copy file"))}\n{Source}\n→ {Destination}";

    internal static AssistantFileTransfer Prepare(string sourceFolder, string fileName, string destinationFolder, bool move)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Trim() != fileName || fileName.EndsWith('.') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException(L("Укажи точное имя одного файла, включая расширение.", "Enter the exact name of one file."));
        string source = Path.Combine(sourceFolder, fileName);
        string destination = Path.Combine(destinationFolder, fileName);
        var sourceInfo = new FileInfo(source);
        EditableFile.RejectReparsePoints(source);
        if ((sourceInfo.Attributes & FileAttributes.Directory) != 0)
            throw new IOException(L("Указанный путь ведёт к папке.", "The source is a folder."));
        CheckDestination(destination, source, move);
        return new(source, destination, move, sourceInfo.Length, sourceInfo.LastWriteTimeUtc);
    }

    internal async Task ExecuteAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        EditableFile.RejectReparsePoints(Source);
        CheckDestination(Destination, Source, Move);
        var current = new FileInfo(Source);
        if (current.Length != Length || current.LastWriteTimeUtc != Modified)
            throw new IOException(L("Исходный файл изменился после предпросмотра.", "The source file changed after preview."));
        if (Move)
        {
            File.Move(Source, Destination);
            return;
        }

        string pending = Path.Combine(Path.GetDirectoryName(Destination)!, $".taptapcat-{Guid.NewGuid():N}.tmp");
        using var source = new FileStream(Source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        try
        {
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await source.CopyToAsync(output, cancellation);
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

    private static void CheckDestination(string destination, string source, bool move)
    {
        EditableFile.RejectReparsePoints(Path.GetDirectoryName(destination)!);
        if (AssistantProject.ExistingAttributes(destination) is not null)
            throw new IOException(L($"В папке назначения уже есть такой путь: {destination}",
                $"The destination already exists: {destination}"));
        if (move && !string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException(L("Перенос между дисками недоступен. Этот файл можно скопировать.",
                "Moving between drives is unavailable. The file can be copied."));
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
