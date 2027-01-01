using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TapTapCat;

public partial class AssistantWindow
{
    private const string CatAccessSetting = "catAccess";
    private static readonly ModelTool RunProjectCommand = ModelTool.Create("run_project_command",
        "Run one PowerShell command in the selected project folder. Use the user's exact command when supplied. " +
        "Use commit_project for a natural-language request to commit staged changes. The app decides if confirmation is required.",
        ("command", "string"));
    private static readonly ModelTool CommitProject = ModelTool.Create("commit_project",
        "Create a Git commit of staged changes in the selected project, with the given commit message. Does not stage or push changes.",
        ("message", "string"));

    private const string MoveProjectToDesktopTool = "move_project_to_desktop";
    private sealed record ProjectCommandReview(AssistantJob Job, ToolCall Call, string Description,
        TaskCompletionSource<bool> Decision);

    private ProjectCommandReview? projectCommandReview;
    private CatAccess catAccess;

    private void InitializeCatAccess()
    {
        catAccess = store.ReadSetting(CatAccessSetting, CatAccess.Careful);
        CatAccessPicker.Items.Add(L("Аккуратный режим", "Careful mode"));
        CatAccessPicker.Items.Add(L("Расширенный доступ", "Extended access"));
        CatAccessPicker.SelectedIndex = catAccess == CatAccess.Dangerous ? 1 : 0;
        AutomationProperties.SetName(CatAccessPicker, L("Режим доступа котика", "Cat access mode"));
        CatAccessPicker.ToolTip = L(
            "В аккуратном режиме перенос требует подтверждения. В расширенном доступе однозначный перенос выполняется сразу, если ты не попросил согласовать его.",
            "Careful mode asks before transfers. Extended access runs unambiguous transfers unless you ask for confirmation.");
    }

    private void ChangeCatAccess(object sender, SelectionChangedEventArgs e)
    {
        var choice = CatAccessPicker.SelectedIndex == 1 ? CatAccess.Dangerous : CatAccess.Careful;
        if (active is not null || choice == catAccess)
            return;
        catAccess = choice;
        store.WriteSetting(CatAccessSetting, choice);
    }

    private static bool IsProjectCommand(ToolCall? call) =>
        call?.Name == RunProjectCommand.Name || call?.Name == CommitProject.Name || call?.Name == MoveProjectToDesktopTool ||
        call?.Name == TransferToolName || call?.Name == ReturnTransferToolName;

    private bool ResolveProjectCommand(bool approved)
    {
        if (projectCommandReview is not { } review || selected != review.Job || shownApproval != review.Call)
            return false;
        review.Decision.TrySetResult(approved);
        return true;
    }

    private async Task<string?> ExecuteProjectCommandAsync(AssistantJob job, ToolCall call, string root, string request,
        CancellationToken cancellation, Action<string> saveResult)
    {
        int clarificationCount = job.ProjectCheckpoint?.Clarifications.Count ?? 0;
        AssistantProjectCommand command;
        try
        {
            using var document = JsonDocument.Parse(call.Arguments);
            var args = document.RootElement;
            bool commit = call.Name == CommitProject.Name;
            (commit ? CommitProject : RunProjectCommand).Validate(args);
            string value = args.GetProperty(commit ? "message" : "command").GetString()!.Trim();
            if (value.Length == 0 || value.Length > (commit ? 500 : 3000) || value.Contains('\0') ||
                (commit && (value.Contains('\r') || value.Contains('\n'))))
                throw new ArgumentException("Invalid command or commit message.");
            command = commit ? new(root, "git commit -m '" + value.Replace("'", "''") + "'", value) : new(root, value);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            const string invalid = "Invalid command arguments.";
            saveResult(invalid);
            runner.Record(job);
            return invalid;
        }

        bool needsReview = HasPlanStage(job)
            ? PlanUserMessages(job).All(message => command.RequiresConfirmation(catAccess, message))
            : command.RequiresConfirmation(catAccess, request);
        if ((needsReview ||
             job.ProjectCheckpoint is { } checkpoint &&
             ProjectRequiresConfirmation(job, checkpoint)) &&
            !await ReviewProjectActionAsync(job, call, command.Review, cancellation))
            return null;

        if (job.ProjectCheckpoint?.Clarifications.Count != clarificationCount)
            return null;

        cancellation.ThrowIfCancellationRequested();
        job.Status = JobStatus.Working;
        SetWorkStage(call.Name == CommitProject.Name
            ? L("Создаю коммит Git…", "Creating a Git commit…")
            : L("Выполняю команду проекта…", "Running a project command…"));
        job.AddStep(command.Review);
        job.ExternalInProgress = true;
        runner.Record(job);
        string result;
        try
        {
            result = await command.RunAsync(cancellation);
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            result = $"Command error: {error.Message}";
        }
        finally
        {
            SetWorkStage(null);
        }
        if (result.StartsWith("The command timed out", StringComparison.Ordinal))
        {
            job.Status = JobStatus.Uncertain;
            job.AddStep(result);
            return null;
        }
        string outcome = result.StartsWith("Exit code: 0", StringComparison.Ordinal)
            ? L("Команда выполнена. Вывод — в журнале поручения.", "Command completed. See the task log for output.")
            : L("Команда завершилась с ошибкой. Вывод — в журнале поручения.", "Command failed. See the task log for output.");
        job.AddStep(result);
        job.Turns.Add(new("assistant", outcome));
        saveResult(result);
        job.ExternalInProgress = false;
        runner.Record(job);
        return result;
    }

    private async Task<bool> ReviewProjectActionAsync(AssistantJob job, ToolCall call, string description,
        CancellationToken cancellation)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        projectCommandReview = new(job, call, description, decision);
        int clarificationCount = job.ProjectCheckpoint?.Clarifications.Count ?? 0;
        job.Pending = call;
        job.Status = JobStatus.Approval;
        runner.Record(job);
        try
        {
            bool approved = await decision.Task.WaitAsync(cancellation);
            if ((job.ProjectCheckpoint?.Clarifications.Count ?? 0) != clarificationCount)
            {
                job.Status = JobStatus.Working;
                return false;
            }
            if (approved)
                return true;
            job.Status = JobStatus.Waiting;
            job.Turns.Add(new("assistant", L("Действие отклонено.", "Action declined.")));
            return false;
        }
        finally
        {
            job.Pending = null;
            projectCommandReview = null;
        }
    }
}
