using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal enum ProjectChangeKind { Edit, File, Directory }

internal sealed record ProjectChange(string RelativePath, string Path, ProjectChangeKind Kind, EditableFile? Original,
    string Content, string Diff)
{
    private static readonly UTF8Encoding NewFileEncoding = new(false, true);

    public string PreviewTitle => Kind switch
    {
        ProjectChangeKind.File => L($"Новый файл · {RelativePath}", $"New file · {RelativePath}"),
        ProjectChangeKind.Directory => L($"Новая папка · {RelativePath}/", $"New folder · {RelativePath}/"),
        _ => RelativePath
    };

    internal void VerifyUnchanged()
    {
        if (Original is not null)
            Original.VerifyUnchanged();
        else if (AssistantProject.ExistingAttributes(Path) is not null)
            throw new StaleFileEditException();
    }

    internal string? Apply(bool backup, string root)
    {
        if (Original is not null)
            return Original.Apply(Content, backup, root);

        string parent = System.IO.Path.GetDirectoryName(Path)!;
        EditableFile.RejectReparsePoints(parent);
        string temporary = System.IO.Path.Combine(parent, $".taptapcat-{Guid.NewGuid():N}.tmp");
        if (Kind == ProjectChangeKind.Directory)
        {
            Directory.CreateDirectory(temporary);
            try { Directory.Move(temporary, Path); }
            finally
            {
                if (Directory.Exists(temporary))
                    Directory.Delete(temporary);
            }
        }
        else
        {
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            try
            {
                File.WriteAllText(temporary, Content, NewFileEncoding);
                File.Move(temporary, Path);
            }
            finally { File.Delete(temporary); }
        }
        return null;
    }

    internal void Revert()
    {
        if (Original is not null)
        {
            Original.Revert(Content);
            return;
        }
        EditableFile.RejectReparsePoints(Path);
        if (Kind == ProjectChangeKind.Directory)
            Directory.Delete(Path);
        else if (File.ReadAllBytes(Path).AsSpan().SequenceEqual(NewFileEncoding.GetBytes(Content)))
            File.Delete(Path);
        else
            throw new StaleFileEditException();
    }
}

internal sealed record ProjectDirectoryListing(string Path, string[] Folders, string[] Files, string[][] SameName, bool Limited);

internal sealed class AssistantProject
{
    private static readonly HashSet<string> ExcludedFolders = new(StringComparer.OrdinalIgnoreCase)
    { "bin", "obj", "dist", "build", "node_modules", "vendor", "packages", "temp", "coverage", "__pycache__", "venv" };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".cs", ".xaml", ".csproj", ".sln", ".slnx", ".props", ".targets", ".json", ".xml",
        ".yaml", ".yml", ".toml", ".ini", ".js", ".jsx", ".ts", ".tsx", ".html", ".css", ".scss", ".py", ".rs",
        ".go", ".java", ".kt", ".cpp", ".c", ".hpp", ".h", ".rb", ".php", ".sql", ".ps1", ".sh", ".vue", ".swift", ".dart"
    };
    private static readonly EnumerationOptions Enumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
    };
    private readonly Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> fileNames = [];
    private readonly Dictionary<string, EditableFile> snapshots = new(StringComparer.OrdinalIgnoreCase);
    internal string Root { get; }
    internal bool IndexLimited { get; private set; }

    internal AssistantProject(string root, CancellationToken cancellation)
    {
        Root = Path.GetFullPath(root);
        EditableFile.RejectReparsePoints(Root);
        var directories = new Queue<string>();
        directories.Enqueue(Root);
        int visited = 0;
        int examined = 0;
        while (directories.TryDequeue(out var directory))
        {
            cancellation.ThrowIfCancellationRequested();
            if (++visited > 600)
            {
                IndexLimited = true;
                break;
            }
            EditableFile.RejectReparsePoints(directory);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory, "*", Enumeration))
            {
                cancellation.ThrowIfCancellationRequested();
                if (++examined > 12000 || fileNames.Count >= 3000)
                {
                    IndexLimited = true;
                    return;
                }
                string name = Path.GetFileName(entry);
                if (name.StartsWith('.') || IsSensitive(name))
                    continue;
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!ExcludedFolders.Contains(name))
                        directories.Enqueue(entry);
                }
                else
                {
                    string relative = Path.GetRelativePath(Root, entry).Replace('\\', '/');
                    fileNames.Add(relative);
                    if (Extensions.Contains(Path.GetExtension(name)) || name is "README" or "Makefile" or "Dockerfile")
                        files.TryAdd(relative, entry);
                }
            }
        }
    }

    private static bool IsSensitive(string name) =>
        name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("credential", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("private-key", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("google-oauth.json", StringComparison.OrdinalIgnoreCase);

    internal object Find(string query)
    {
        var matches = fileNames.Where(path => path.Contains(query.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Take(101).ToArray();
        return new { paths = matches.Take(100).ToArray(), limited = IndexLimited || matches.Length > 100 };
    }

    internal ProjectDirectoryListing ListDirectory(string relative, CancellationToken cancellation)
    {
        const int limit = 100;
        relative = relative.Replace('\\', '/').TrimEnd('/');
        if (relative is "" or ".")
            relative = ".";
        else
            ValidateNewPath(relative, ProjectChangeKind.Directory);
        string root = Path.TrimEndingDirectorySeparator(Root);
        string path = Path.GetFullPath(Path.Combine(root, relative));
        EditableFile.RejectReparsePoints(path);
        for (string? parent = path; parent is not null && !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase);
             parent = Path.GetDirectoryName(parent))
        {
            if ((File.GetAttributes(parent) & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                throw new IOException(L("Папка скрыта или системная.", "The folder is hidden or system-managed."));
        }
        var entries = new List<(string Name, bool Folder)>();
        var options = new EnumerationOptions { AttributesToSkip = Enumeration.AttributesToSkip };
        foreach (string entry in Directory.EnumerateFileSystemEntries(path, "*", options))
        {
            cancellation.ThrowIfCancellationRequested();
            string name = Path.GetFileName(entry);
            if (name.StartsWith('.') || IsSensitive(name))
                continue;
            entries.Add((name, (File.GetAttributes(entry) & FileAttributes.Directory) != 0));
            if (entries.Count > limit)
                break;
        }
        var sorted = entries.Take(limit).OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] names = sorted.Where(entry => !entry.Folder).Select(entry => entry.Name).ToArray();
        var variants = names.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(Path.GetExtension).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .Select(group => group.ToArray()).ToArray();
        return new(relative, sorted.Where(entry => entry.Folder).Select(entry => entry.Name).ToArray(),
            names, variants, entries.Count > limit);
    }

    internal object Search(string query, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Enter a nonempty search term.");
        var matches = new List<object>();
        var candidates = files.Take(500);
        foreach (var (relative, path) in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            string text;
            try { text = EditableFile.Read(path).Text; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;
                matches.Add(new { path = relative, line = i + 1, text = lines[i][..Math.Min(250, lines[i].Length)] });
                if (matches.Count == 40)
                    return new { matches, limited = true };
            }
        }
        return new { matches, limited = IndexLimited || files.Count > 500 };
    }

    internal string Read(string relative)
    {
        string key = relative.Replace('\\', '/');
        if (!files.TryGetValue(key, out string? path))
            throw new ArgumentException(fileNames.Contains(key, StringComparer.OrdinalIgnoreCase)
                ? "This file format is listed in the project, but the project source reader cannot open it."
                : "Choose a relative file path from the project.");
        var snapshot = EditableFile.Read(path);
        snapshots[key] = snapshot;
        return snapshot.Text;
    }

    internal void RestoreRead(string relative, string fingerprint)
    {
        Read(relative);
        if (snapshots[relative].Fingerprint != fingerprint)
        {
            snapshots.Remove(relative);
            throw new StaleFileEditException();
        }
    }

    internal Dictionary<string, string> ReadFingerprints() =>
        snapshots.ToDictionary(entry => entry.Key, entry => entry.Value.Fingerprint, StringComparer.OrdinalIgnoreCase);

    internal ProjectChange[] Prepare(JsonElement arguments)
    {
        if (!arguments.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array ||
            changes.GetArrayLength() is < 1 or > 12)
            throw new ArgumentException("Propose between 1 and 12 changes.");
        var result = new List<ProjectChange>();
        var proposedPaths = new Dictionary<string, ProjectChangeKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes.EnumerateArray())
        {
            string relative = change.GetProperty("path").GetString()?.Replace('\\', '/') ?? "";
            var kind = (change.TryGetProperty("kind", out var value) ? value.GetString() : "edit") switch
            {
                "edit" => ProjectChangeKind.Edit,
                "create_file" => ProjectChangeKind.File,
                "create_directory" => ProjectChangeKind.Directory,
                _ => throw new ArgumentException("Choose edit, create_file, or create_directory.")
            };
            if (!proposedPaths.TryAdd(relative, kind))
                throw new ArgumentException("List each project path only once.");
            string content = change.GetProperty("content").GetString() ??
                throw new ArgumentException("Provide text content, or an empty string for a folder.");
            if (kind == ProjectChangeKind.Edit)
            {
                if (!snapshots.TryGetValue(relative, out var original))
                    throw new ArgumentException("Read each project file before proposing an edit.");
                string updated = original.Prepare(content);
                if (updated != original.Text)
                    result.Add(new(relative, original.Path, kind, original, updated, FileEditDiff.Compare(original.Text, updated)));
                continue;
            }

            ValidateNewPath(relative, kind);
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (ExistingAttributes(path) is not null)
                throw new IOException(L($"Путь уже существует: {relative}", $"Path already exists: {relative}"));
            if (kind == ProjectChangeKind.Directory && content.Length != 0)
                throw new ArgumentException("A folder must have empty content.");
            string text = EditableFile.PrepareText(content);
            string diff = kind == ProjectChangeKind.Directory ? L("Создать папку", "Create folder")
                : text.Length == 0 ? L("Создать пустой файл", "Create empty file")
                : string.Join(Environment.NewLine, (text.EndsWith('\n') ? text[..^1] : text)
                    .Split('\n').Select(line => "+ " + line));
            result.Add(new(relative, path, kind, null, text, diff));
        }

        var parents = new Dictionary<string, ProjectChange>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in result.Where(change => change.Kind != ProjectChangeKind.Edit))
        {
            for (int end = change.RelativePath.IndexOf('/'); end >= 0; end = change.RelativePath.IndexOf('/', end + 1))
            {
                string relative = change.RelativePath[..end];
                string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
                if (proposedPaths.TryGetValue(relative, out var kind) && kind != ProjectChangeKind.Directory)
                    throw new IOException(L($"Файл не может быть родительской папкой: {relative}",
                        $"A file cannot be a parent folder: {relative}"));
                if (ExistingAttributes(path) is { } attributes)
                {
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System))
                        != FileAttributes.Directory)
                        throw new IOException(L($"Папка недоступна: {relative}", $"Folder is unavailable: {relative}"));
                }
                else if (!proposedPaths.ContainsKey(relative))
                    parents.TryAdd(relative, new(relative, path, ProjectChangeKind.Directory, null, "", L("Создать папку", "Create folder")));
            }
        }
        return parents.Values.Concat(result).OrderBy(change => change.Kind != ProjectChangeKind.Directory)
            .ThenBy(change => change.Kind == ProjectChangeKind.Directory ? change.RelativePath.Count(character => character == '/') : 0)
            .ToArray();
    }

    private static void ValidateNewPath(string relative, ProjectChangeKind kind)
    {
        string[] segments = relative.Split('/');
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            bool directory = index < segments.Length - 1 || kind == ProjectChangeKind.Directory;
            if (segment.Length == 0 || segment.StartsWith('.') || segment.EndsWith('.') || segment.Trim() != segment ||
                segment.Contains('~') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsSensitive(segment) ||
                (directory && ExcludedFolders.Contains(segment)) ||
                Regex.IsMatch(segment.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new ArgumentException(L($"Недопустимый путь проекта: {relative}", $"Invalid project path: {relative}"));
        }
    }

    internal static FileAttributes? ExistingAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
