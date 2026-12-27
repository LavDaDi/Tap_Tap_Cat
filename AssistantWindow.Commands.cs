using System;
using System.ComponentModel;
using System.IO;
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

    private sealed record ProjectCommandReview(AssistantJob Job, ToolCall Call, AssistantProjectCommand Command,
        TaskCompletionSource<bool> Decision);

    private ProjectCommandReview? projectCommandReview;
    private CatAccess catAccess;

    private void InitializeCatAccess()
    {
        catAccess = store.ReadSetting(CatAccessSetting, CatAccess.Careful);
        CatAccessPicker.Items.Add(L("Аккуратный котик", "Careful cat"));
        CatAccessPicker.Items.Add(L("Опасный котик", "Dangerous cat"));
        CatAccessPicker.SelectedIndex = catAccess == CatAccess.Dangerous ? 1 : 0;
        AutomationProperties.SetName(CatAccessPicker, L("Режим доступа котика", "Cat access mode"));
        CatAccessPicker.ToolTip = L(
            "Аккуратный котик спрашивает перед командами и Git, если ты их прямо не попросил. Опасный выполняет сразу, если ты не попросил спросить.",
            "Careful cat asks before running commands and Git unless you requested them directly. Dangerous cat runs them unless you ask it to confirm.");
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
        call?.Name == RunProjectCommand.Name || call?.Name == CommitProject.Name;

    private bool ResolveProjectCommand(bool approved)
    {
        if (projectCommandReview is not { } review || selected != review.Job || shownApproval != review.Call)
            return false;
        review.Decision.TrySetResult(approved);
        return true;
    }

    private async Task<string?> ExecuteProjectCommandAsync(AssistantJob job, ToolCall call, string root, string request,
        CancellationToken cancellation)
    {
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
                return "Invalid command or commit message.";
            command = commit ? new(root, "git commit -m '" + value.Replace("'", "''") + "'", value) : new(root, value);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return "Invalid command arguments.";
        }

        if (command.RequiresConfirmation(catAccess, request))
        {
            var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            projectCommandReview = new(job, call, command, decision);
            job.Pending = call;
            job.Status = JobStatus.Approval;
            runner.Record(job);
            try
            {
                if (!await decision.Task.WaitAsync(cancellation))
                {
                    job.Status = JobStatus.Waiting;
                    job.Turns.Add(new("assistant", L("Команда отклонена.", "Command declined.")));
                    return null;
                }
            }
            finally
            {
                job.Pending = null;
                projectCommandReview = null;
            }
        }
        cancellation.ThrowIfCancellationRequested();
        job.Status = JobStatus.Working;
        job.AddStep(command.Review);
        job.ExternalInProgress = true;
        runner.Record(job);
        try
        {
            return await command.RunAsync(cancellation);
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return $"Command error: {error.Message}";
        }
        finally
        {
            job.ExternalInProgress = false;
            runner.Record(job);
        }
    }
}
