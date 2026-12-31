using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record LocalFileTransfer(string Name, string Source, string Destination, bool Move)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Greeting = @"^\s*(?:(?:братан|котик|пожалуйста),?\s+)*";
    private const string SourceFolder = """(?<source>загрузок|"[^"]+"|`[^`]+`)""";
    private const string Operation = @"(?<operation>перенеси|перемести|скопируй)";
    private static readonly Regex TakeThenTransfer = new(Greeting +
        @"возьми\s+файл\s+из\s+" + SourceFolder + @"\s+(?<name>.+?)\s+и\s+" + Operation + @"(?:\s+его)?\s+в\s+(?<target>.+)$", Options);
    private static readonly Regex TransferByName = new(Greeting + Operation +
        @"\s+файл\s+(?<name>.+?)\s+из\s+" + SourceFolder + @"\s+в\s+(?<target>.+)$", Options);

    internal static bool IsTakeRequest(string request) => TakeThenTransfer.IsMatch(request);

    internal static LocalFileTransfer? Parse(string request, string? project)
    {
        var match = TakeThenTransfer.Match(request);
        if (!match.Success)
            match = TransferByName.Match(request);
        if (!match.Success)
            return null;

        string target = match.Groups["target"].Value.Trim().TrimEnd('.', '!', '?');
        string? destination = target.ToLowerInvariant() switch
        {
            "документы" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "проект" or "наш проект" or "текущий проект" or "выбранный проект" => project ?? "",
            _ when Regex.IsMatch(target, @"^(?:(?:наш |текущий |выбранный )?проект\s+в\s+)?папку\s+(?:с документами|docs)(?:\s+проекта)?$", Options)
                => project is not null ? Path.Combine(project, "docs") : "",
            _ when target.StartsWith('"') && target.EndsWith('"') ||
                target.StartsWith('`') && target.EndsWith('`')
                => Path.IsPathFullyQualified(Unquote(target)) ? Unquote(target) : null,
            _ => null
        };
        if (destination is null)
            return null;

        string source = match.Groups["source"].Value;
        source = source.Equals("загрузок", StringComparison.OrdinalIgnoreCase)
            ? AssistantFileTransfer.DownloadsFolder() : Unquote(source);
        if (source.Length != 0 && !Path.IsPathFullyQualified(source))
            return null;
        string name = Unquote(match.Groups["name"].Value);
        bool move = !match.Groups["operation"].Value.Equals("скопируй", StringComparison.OrdinalIgnoreCase);
        return new(name, source, destination, move);
    }

    internal string[] FindCandidates(CancellationToken cancellation)
    {
        AssistantFileTransfer.ValidateName(Name);
        if (!Directory.Exists(Source))
            throw new DirectoryNotFoundException(L("Исходная папка недоступна.", "The source folder is unavailable."));
        EditableFile.RejectReparsePoints(Source);
        return Directory.EnumerateFiles(Source)
            .Select(path =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Path.GetFileName(path);
            })
            .Where(name => Equal(name, Name) || Equal(Path.GetFileNameWithoutExtension(name), Name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static LocalTransferChoice? Choose(string? answer, string[] candidates)
    {
        if (string.IsNullOrWhiteSpace(answer) || IsAcknowledgement(answer))
            return candidates.Length == 1 ? new(candidates, false) : null;

        string choice = Unquote(answer).TrimEnd('.', '!', '?');
        var exact = candidates.Where(name => Equal(name, choice)).ToArray();
        if (exact.Length == 1)
            return new(exact, false);
        choice = Regex.Replace(choice, @"^(?:а\s+)?(?:(?:давай(?:\s+ты)?|возьми|выбери|use)\s+)", "", Options);
        var group = Regex.Match(choice,
            @"^(?:оба|обе|эти два файла|both)(?<group> (?:в (?:одну |новую )?папку|into (?:a |one )?folder))?$", Options);
        if (candidates.Length == 2 && group.Success)
            return new(candidates, group.Groups["group"].Success);
        if (candidates.Length == 2 && Regex.IsMatch(choice,
            @"^собер(?:и|ешь) эти два файла в папку и перенес(?:и|ешь) саму папку$", Options))
            return new(candidates, true);

        string normalized = Regex.Replace(choice, @"^(?:тхт|текстов\w*(?: файл)?)$", "txt", Options);
        normalized = Regex.Replace(normalized, @"\b(?:пдф|пэдээф)\b", "pdf", Options);
        var formats = candidates.Where(name => Path.GetExtension(name).TrimStart('.') is { Length: > 0 } ext &&
            Equal(normalized.TrimStart('.'), ext)).ToArray();
        if (formats.Length == 1)
            return new(formats, false);
        bool first = Regex.IsMatch(choice, @"^(?:первый|первую|first|1)$", Options);
        bool second = Regex.IsMatch(choice, @"^(?:второй|вторую|second|2)$", Options);
        if (candidates.Length == 2 && first != second)
            return new([candidates[first ? 0 : 1]], false);
        return null;
    }

    internal static bool IsAcknowledgement(string answer) =>
        Regex.IsMatch(answer.Trim(), @"^(?:выбрал[аи]?|готово|да|ок|ok|дальше)[.!]?$", Options);

    private static bool Equal(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
    private static string Unquote(string value) => value.Trim().Trim('"', '`', '«', '»').Trim();
}

internal sealed record LocalTransferChoice(string[] Files, bool Together);
