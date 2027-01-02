using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

public partial class AssistantWindow
{
    private static readonly Regex DesktopMoveRequest = new(
        @"^(?:пожалуйста,?\s+|please\s+)?(?:(?:создай папку на рабочем столе и перенеси туда|(?:перенеси|перемести))\s+(?:(?:этот|текущий|выбранный)\s+)?проект(?:\s+на рабочий стол)?|move\s+(?:(?:this|the selected|the current|the)\s+)?project\s+to\s+(?:my |the )?desktop)(?:[, ]+(?:но )?(?:сначала спроси(?: меня)?|ask me first))?[.!]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsDesktopMoveRequest(string request) =>
        DesktopMoveRequest.IsMatch(request) &&
        (request.Contains("рабоч", StringComparison.OrdinalIgnoreCase) || request.Contains("desktop", StringComparison.OrdinalIgnoreCase));

    private async Task MoveSelectedProjectToDesktopAsync(AssistantJob job, string path, string request,
        CancellationToken cancellation)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop))
            throw new IOException(L("Папка рабочего стола недоступна.", "The desktop folder is unavailable."));

        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string name = Path.GetFileName(source);
        if (name.Length == 0)
            throw new IOException(L("Нельзя перенести корень диска.", "The root of a drive cannot be moved."));
        string destination = Path.Combine(desktop, name);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            job.Turns.Add(new("assistant", L($"Проект уже на рабочем столе: {destination}", $"The project is already on the desktop: {destination}")));
            job.Status = JobStatus.Done;
            return;
        }

        string description = L($"Перенести проект\n{source}\n→ {destination}", $"Move project\n{source}\n→ {destination}");
        if (AssistantProjectCommand.UserRequestsConfirmation(request) &&
            !await ReviewProjectActionAsync(job, new(Guid.NewGuid().ToString("N"), MoveProjectToDesktopTool, "{}"),
                description, cancellation))
            return;

        job.Status = JobStatus.Working;
        SetWorkStage(L("Переношу папку проекта на рабочий стол…", "Moving the project folder to the desktop…"));
        job.AddStep(description);
        job.ExternalInProgress = true;
        runner.Record(job);
        try
        {
            await Task.Run(() => MoveProjectDirectory(source, destination), cancellation);
            job.EditablePath = destination;
            projectPreviews.Remove(job.Id);
            job.Turns.Add(new("assistant", L($"Проект перенесён на рабочий стол: {destination}", $"Project moved to the desktop: {destination}")));
            job.Status = JobStatus.Done;
        }
        finally
        {
            job.ExternalInProgress = false;
            SetWorkStage(null);
        }
    }

    internal static void MoveProjectDirectory(string source, string destination)
    {
        EditableFile.RejectReparsePoints(source);
        EditableFile.RejectReparsePoints(Path.GetDirectoryName(destination)!);
        if (AssistantProject.ExistingAttributes(destination) is not null)
            throw new IOException(L($"Путь назначения уже занят: {destination}", $"Destination already exists: {destination}"));
        if (!string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException(L("Рабочий стол находится на другом диске. Перенос между дисками сейчас недоступен.",
                "The desktop is on a different drive. Moving across drives is currently unavailable."));
        Directory.Move(source, destination);
    }
}
