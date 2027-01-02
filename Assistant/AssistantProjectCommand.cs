using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record AssistantProjectCommand(string Root, string Text, string? CommitMessage = null)
{
    private const int OutputLimit = 8000;
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex ConfirmationRequest = new(
        @"\b(спроси(?:те)?|уточни(?:те)? у меня|запроси(?:те)? подтверждение|согласуй(?:те)? со мной|подтвер[дж][а-яё]* со мной|(?:после|только с) (?:моего |моим )?(?:подтверждения|подтверждением|разрешения|разрешением)|без (?:моего )?(?:подтверждения|разрешения) не|ask(?: me)?|after (?:my )?(?:approval|confirmation|permission)|confirm with me|wait for (?:my )?(?:approval|confirmation))\b",
        IgnoreCase);
    private static readonly Regex SkipConfirmation = new(
        @"\b(не (?:спрашивай|спрашивать)|(?:do not|don't) ask)\b",
        IgnoreCase);
    private static readonly Regex ExplicitCommand = new(
        @"^(?:пожалуйста,?\s+|please\s+)?(?:выполни|запусти|введи|run|execute)(?:\s+(?:команду|the command))?\s*[: ]\s*(?<command>.+)$", IgnoreCase);
    private static readonly Regex NextStep = new(@"(?:,\s*|\s+)(?:затем|а затем|потом|then)\s+", IgnoreCase);
    private static readonly Regex RiskyGitChange = new(
        @"\bgit(?:\.exe)?\b[^\r\n;|&]*?\s(?:clean|checkout|restore)\b|\bgit(?:\.exe)?\b[^\r\n;|&]*?\sreset\b[^\r\n;|&]*?\s--hard\b",
        IgnoreCase);

    internal string Review => $"{L("Запустить в папке", "Run in folder")}\n{Root}\n\n{Text}";

    internal static bool UserRequestsConfirmation(string request) =>
        ConfirmationRequest.IsMatch(SkipConfirmation.Replace(request, ""));

    internal static bool UserRequestsFilePreview(string request) =>
        Regex.IsMatch(request, @"\b(?:предложи(?:те)? (?:создать|изменить|правки)|покажи(?:те)? (?:предпросмотр|правки перед применением)|show (?:me )?(?:a |the )?preview|preview (?:the )?changes before applying)\b",
            IgnoreCase);

    internal bool RequiresConfirmation(CatAccess access, string request)
    {
        if (UserRequestsConfirmation(request))
            return true;
        if (access == CatAccess.Dangerous && !RiskyGitChange.IsMatch(Text))
            return false;

        string instruction = request.Trim();
        var explicitCommand = ExplicitCommand.Match(instruction);
        string literal = explicitCommand.Success ? explicitCommand.Groups["command"].Value.Trim() : instruction;
        if (explicitCommand.Success && !string.Equals(Text, literal, StringComparison.Ordinal))
        {
            var nextStep = NextStep.Match(literal);
            if (nextStep.Success)
                literal = literal[..nextStep.Index].TrimEnd();
        }
        if (literal.Length >= 2 && literal[0] == '`' && literal[^1] == '`')
            literal = literal[1..^1];
        if (CommitMessage is null && !literal.Contains('\n') && !literal.Contains('\r') &&
            string.Equals(Text, literal, StringComparison.Ordinal) &&
            (explicitCommand.Success || Regex.IsMatch(literal, @"^(?:git|dotnet|npm|pnpm|yarn|cargo|pytest|python|go|mvn|gradle)\s", IgnoreCase)))
            return false;

        // Only these command forms can use a natural-language request as authorization.
        // Arguments and shell operators in all other forms require an exact request or approval.
        string? intent = CommitMessage is not null
            ? @"(?:сделай|создай|выполни|можешь (?:сделать|создать)) (?:git[- ]?)?коммит|закоммить(?: изменения| это)?|(?:make|create) (?:a |the )?(?:git )?commit|commit (?:the )?changes"
            : Text switch
            {
                "git status" => @"(?:покажи|проверь) статус (?:git|репозитория)|(?:show|check) (?:the )?git status",
                "git diff" => @"(?:покажи|выведи) (?:git diff|разницу|дифф)|show (?:the )?(?:git )?diff",
                "git push" => @"(?:сделай|выполни) (?:git push|пуш)|запушь(?: изменения)?|push (?:the )?changes",
                "git pull" => @"(?:сделай|выполни) (?:git pull|пулл)|подтяни изменения|pull (?:the )?changes",
                "dotnet test" or "npm test" or "pnpm test" or "yarn test" or "pytest" or "cargo test" or "go test ./..." =>
                    @"(?:запусти|прогони|выполни) тесты|run (?:the )?tests",
                "dotnet build" or "npm run build" or "pnpm build" or "yarn build" or "cargo build" or "go build ./..." =>
                    @"(?:собери|сбилдь) проект|(?:run (?:the )?build|build (?:the )?project)",
                _ => null
            };
        const string prefix = @"^(?:давай\s+|пожалуйста,?\s+|please\s+|can you\s+)?" +
            @"(?:(?:исправь|поправь|обнови|измени|fix|update|edit) [^""«»`?!\r\n]+? (?:и|затем|and|then) )?";
        return intent is null || !Regex.IsMatch(instruction,
            prefix + "(?:" + intent + @")(?:,? пожалуйста)?[.!?]?$", IgnoreCase);
    }

    internal async Task<string> RunAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        EditableFile.RejectReparsePoints(Root);
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (CommitMessage is { } message)
        {
            startInfo.FileName = FindGit();
            startInfo.ArgumentList.Add("commit");
            startInfo.ArgumentList.Add("-m");
            startInfo.ArgumentList.Add(message);
        }
        else
        {
            startInfo.FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            foreach (string flag in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand" })
                startInfo.ArgumentList.Add(flag);
            string script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" +
                "$ProgressPreference = 'SilentlyContinue'\n" +
                "$ErrorActionPreference = 'Stop'\n" + Text + "\nif (-not $?) { exit 1 }";
            startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the command.");
        process.StandardInput.Close();
        var output = ReadOutputAsync(process.StandardOutput, deadline.Token);
        var errors = ReadOutputAsync(process.StandardError, deadline.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), output, errors);
            return string.Join("\n", new[] { $"Exit code: {process.ExitCode}", await output, CleanPowerShellOutput(await errors) }
                .Where(part => !string.IsNullOrWhiteSpace(part))).TrimEnd();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            cancellation.ThrowIfCancellationRequested();
            return "The command timed out after five minutes. Check the actual outcome before retrying.";
        }
    }

    internal static string CleanPowerShellOutput(string output)
    {
        var marker = Regex.Match(output, @"(?m)^#< CLIXML\r?$");
        if (!marker.Success)
            return output;

        XNamespace ns = "http://schemas.microsoft.com/powershell/2004/04";
        try
        {
            using var input = new StringReader(output[(marker.Index + marker.Length)..].Trim());
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = OutputLimit + 256
            });
            var root = XDocument.Load(reader).Root;
            if (root?.Name != ns + "Objs")
                return output;

            var cleaned = new StringBuilder(output[..marker.Index]);
            foreach (var item in root.Elements())
            {
                if (string.Equals((string?)item.Attribute("S"), "progress", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? value = item.Name == ns + "S" ? item.Value : item.Element(ns + "ToString")?.Value;
                // Preserve unfamiliar records until there is a readable representation for them.
                value ??= item.ToString(SaveOptions.DisableFormatting);
                string decoded = Regex.Replace(value, "_x([0-9a-fA-F]{4})_", match =>
                    ((char)Convert.ToInt32(match.Groups[1].Value, 16)).ToString());
                cleaned.AppendLine(decoded.TrimEnd('\r', '\n'));
            }
            return cleaned.ToString().TrimEnd();
        }
        catch (XmlException)
        {
            return output;
        }
    }

    private static string FindGit()
    {
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory))
                continue;
            string candidate = Path.Combine(directory, "git.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException(L("Git не найден в PATH.", "Git was not found on PATH."));
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, CancellationToken cancellation)
    {
        var result = new StringBuilder();
        var buffer = new char[2048];
        bool truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellation)) > 0)
        {
            int kept = Math.Min(read, OutputLimit - result.Length);
            result.Append(buffer, 0, kept);
            truncated |= kept < read;
        }
        if (truncated)
            result.AppendLine().Append("[Output truncated]");
        return result.ToString();
    }
}
