using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace TapTapCat;

internal sealed record ProjectChange(string RelativePath, EditableFile Original, string Content, string Diff);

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
                if (++examined > 12000 || files.Count >= 3000)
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
                else if (Extensions.Contains(Path.GetExtension(name)) || name is "README" or "Makefile" or "Dockerfile")
                    files.TryAdd(Path.GetRelativePath(Root, entry).Replace('\\', '/'), entry);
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
        var matches = files.Keys.Where(path => path.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Take(101).ToArray();
        return new { paths = matches.Take(100).ToArray(), limited = IndexLimited || matches.Length > 100 };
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
            throw new ArgumentException("Choose a relative file path returned by project search.");
        var snapshot = EditableFile.Read(path);
        snapshots[key] = snapshot;
        return snapshot.Text;
    }

    internal ProjectChange[] Prepare(JsonElement arguments)
    {
        if (!arguments.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array ||
            changes.GetArrayLength() is < 1 or > 12)
            throw new ArgumentException("Propose between 1 and 12 files.");
        var result = new List<ProjectChange>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes.EnumerateArray())
        {
            string relative = change.GetProperty("path").GetString()?.Replace('\\', '/') ?? "";
            if (!snapshots.TryGetValue(relative, out var original) || !seen.Add(relative))
                throw new ArgumentException("Read each project file before proposing an edit and list it only once.");
            string proposed = original.Prepare(change.GetProperty("content").GetString() ??
                throw new ArgumentException("Provide complete replacement text."));
            if (proposed != original.Text)
                result.Add(new(relative, original, proposed, FileEditDiff.Compare(original.Text, proposed)));
        }
        return result.ToArray();
    }
}
