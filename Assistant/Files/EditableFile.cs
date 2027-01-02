using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed class EditableFile
{
    internal const int TextLimit = 24000;
    private const int ByteLimit = TextLimit * 4 + 4;
    private readonly byte[] original;
    private readonly Encoding encoding;
    private readonly string lineEnding;
    internal string Path { get; }
    internal string Text { get; }
    internal string Fingerprint => Convert.ToHexString(SHA256.HashData(original));

    private EditableFile(string path, byte[] original, Encoding encoding, string text, string lineEnding)
    {
        Path = path;
        this.original = original;
        this.encoding = encoding;
        Text = text;
        this.lineEnding = lineEnding;
    }

    internal static EditableFile Read(string selection)
    {
        string path = System.IO.Path.GetFullPath(selection);
        using var stream = Open(path);
        byte[] bytes = ReadBytes(stream);
        ReadOnlySpan<byte> prefix = bytes;
        Encoding encoding = prefix.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? new UTF8Encoding(true, true)
            : prefix.StartsWith(new byte[] { 0xFF, 0xFE }) ? new UnicodeEncoding(false, true, true)
            : prefix.StartsWith(new byte[] { 0xFE, 0xFF }) ? new UnicodeEncoding(true, true, true)
            : new UTF8Encoding(false, true);
        string text;
        try { text = encoding.GetString(bytes.AsSpan(encoding.GetPreamble().Length)); }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException(L("Выбери текстовый файл в UTF-8 или UTF-16 с BOM.",
                "Choose a text file in UTF-8 or UTF-16 with a BOM."));
        }
        ValidateText(text);
        string normalized = NormalizeLineEndings(text);
        string lineEnding = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : text.Contains('\r') ? "\r" : Environment.NewLine;
        if (normalized.Replace("\n", lineEnding) != text)
            throw new InvalidDataException(L("В файле смешаны разные переводы строк.", "The file uses mixed line endings."));
        return new(path, bytes, encoding, normalized, lineEnding);
    }

    internal string Prepare(string proposed) => PrepareText(proposed);

    internal static string PrepareText(string proposed)
    {
        ValidateText(proposed);
        return NormalizeLineEndings(proposed);
    }

    internal void VerifyUnchanged()
    {
        using var current = Open(Path);
        if (!ReadBytes(current).AsSpan().SequenceEqual(original))
            throw new StaleFileEditException();
        if ((File.GetAttributes(Path) & FileAttributes.ReadOnly) != 0)
            throw new IOException(L("Файл доступен только для чтения.", "The file is read-only."));
    }

    internal void Revert(string applied)
    {
        byte[] expected = encoding.GetPreamble().Concat(encoding.GetBytes(applied.Replace("\n", lineEnding))).ToArray();
        new EditableFile(Path, expected, encoding, applied, lineEnding).Apply(Text, createBackup: false);
    }

    internal string? Apply(string approved, bool createBackup, string? backupRoot = null)
    {
        string updated = Prepare(approved);
        if (updated != approved || updated == Text)
            throw new InvalidOperationException(L("Сначала подготовь сравнение с изменениями.", "Prepare a preview with changes first."));
        // Keep the original open without granting write sharing until the replacement finishes.
        using var current = Open(Path);
        if (!ReadBytes(current).AsSpan().SequenceEqual(original))
            throw new StaleFileEditException();

        string directory = System.IO.Path.GetDirectoryName(Path)!;
        string id = Guid.NewGuid().ToString("N");
        string temporary = System.IO.Path.Combine(directory, $".taptapcat-{id}.tmp");
        string? backup = null;
        if (createBackup)
        {
            string backupDirectory = System.IO.Path.Combine(backupRoot ?? directory, "temp");
            Directory.CreateDirectory(backupDirectory);
            RejectReparsePoints(backupDirectory);
            backup = System.IO.Path.Combine(backupDirectory, $"TapTapCat-{id}.bak");
        }
        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                output.Write(encoding.GetPreamble());
                output.Write(encoding.GetBytes(updated.Replace("\n", lineEnding)));
                output.Flush(flushToDisk: true);
            }
            catch
            {
                output.Dispose();
                DeleteTemporary(temporary);
                throw;
            }
        }

        try
        {
            using var latest = Open(Path);
            if (!ReadBytes(latest).AsSpan().SequenceEqual(original))
                throw new StaleFileEditException();
            File.Replace(temporary, Path, backup);
            return backup;
        }
        finally { DeleteTemporary(temporary); }
    }

    private static FileStream Open(string path)
    {
        RejectReparsePoints(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    }

    internal static void RejectReparsePoints(string path)
    {
        for (string? entry = path; entry is not null; entry = System.IO.Path.GetDirectoryName(entry))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(L("Выбери файл по его фактическому пути, без символических ссылок.",
                    "Choose the file at its actual path, without symbolic links."));
        }
    }

    private static byte[] ReadBytes(FileStream file)
    {
        if (file.Length > ByteLimit)
            throw TooLong();
        var buffer = new byte[(int)file.Length];
        file.ReadExactly(buffer);
        return buffer;
    }

    private static void ValidateText(string text)
    {
        if (text.Length > TextLimit)
            throw TooLong();
        if (text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException(L("Для редактирования нужен обычный текстовый файл.",
                "Editing requires a plain text file."));
    }

    private static InvalidDataException TooLong() =>
        new(L($"Поддерживаются файлы до {TextLimit:N0} символов.", $"Files up to {TextLimit:N0} characters are supported."));

    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed class StaleFileEditException() : IOException(L(
    "Исходник изменился после предпросмотра. Подготовь изменения заново.",
    "The original changed after preview. Prepare the changes again."));
