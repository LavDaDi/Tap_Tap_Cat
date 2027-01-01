using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace TapTapCat;

public partial class AssistantWindow
{
    private bool drainingQueue;

    private void QueueNewJob(string text)
    {
        var job = new AssistantJob
        {
            Title = text[..Math.Min(text.Length, 90)],
            EditablePath = newChatEditablePath,
            EditProject = newChatEditProject,
            FilePreferences = newChatFilePreferences,
            PlanningEnabled = newChatPlanningEnabled,
            PlanAutoApprove = newChatPlanAutoApprove,
            Status = JobStatus.Queued
        };
        if (job.PlanningEnabled)
            PrepareExecutionPlan(job);
        bool cancelReminder = !job.PlanningEnabled && LocalRequests.IsReminderCancellation(text);
        bool clearReturn = !job.PlanningEnabled && !cancelReminder && IsFileReturnRequest(text);
        bool transfer = !job.PlanningEnabled && !cancelReminder && !clearReturn && IsFileTransferRequest(text);
        if (transfer)
            job.FileTransferStart = 0;
        if (clearReturn)
            job.FileReturnStart = 0;
        try
        {
            if (!transfer && !clearReturn && !cancelReminder)
                ImportAttachments(job);
            job.Turns.Add(new("user", text));
            store.Save(job);
            SelectNewJob(job);
            Prompt.Clear();
            attachments.Clear();
            VoiceState.Text = "";
            Refresh();
            ScheduleQueue();
        }
        catch (Exception error) { VoiceState.Text = error.Message; }
    }

    private void CancelQueued(object sender, RoutedEventArgs e)
    {
        if (selected is not { Status: JobStatus.Queued } job)
            return;
        job.Status = JobStatus.Cancelled;
        job.FileTransferStart = null;
        job.FileReturnStart = null;
        job.Turns.Add(new("assistant", L("Поручение убрано из очереди.", "Task removed from the queue.")));
        runner.Record(job);
        ScheduleQueue();
    }

    private void RefreshQueue()
    {
        int count = history.Count(job => job.Status == JobStatus.Queued);
        QueueSummary.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        QueueSummary.Text = L($"В очереди: {count}", $"Queued: {count}");
        if (count > 0 && activeJob is { } running)
            QueueSummary.Text += "\n" + L($"Текущее: {running.Title}", $"Current: {running.Title}");
        QueueSummary.ToolTip = count > 0 ? QueueSummary.Text : null;
        CancelQueuedButton.Visibility = selected?.Status == JobStatus.Queued ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScheduleQueue()
    {
        if (drainingQueue || exiting || models.IsPaused || active is not null ||
            !history.Any(job => job.Status == JobStatus.Queued))
            return;
        drainingQueue = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrainQueue));
    }

    private async void DrainQueue()
    {
        bool waitingForConsent = false;
        try
        {
            while (!exiting && !models.IsPaused && active is null &&
                history.AsEnumerable().Reverse().FirstOrDefault(job => job.Status == JobStatus.Queued) is { } job)
            {
                try
                {
                    string request = job.Turns[^1].Text;
                    var options = Options;
                    if (job is { PlanningEnabled: true, ExecutionPlan.DraftPending: true })
                    {
                        if (options.Kind == ModelKind.None)
                            throw new InvalidOperationException(L("Для составления плана нужна подключённая модель.",
                                "A connected model is required to draft a plan."));
                        await DraftExecutionPlanAsync(job, options);
                        continue;
                    }
                    bool returnTransfer = job.FileReturnStart is not null;
                    bool transfer = job.FileTransferStart is not null || returnTransfer;
                    string? path = LocalRequests.IsReminderCancellation(request) ? null : job.EditablePath;
                    if (options.Kind == ModelKind.None && !transfer &&
                        path is not null && !(job.EditProject && IsDesktopMoveRequest(request)))
                        throw new InvalidOperationException(L("Для этого поручения нужна подключённая модель.",
                            "This task requires a connected model."));
                    if (!transfer && path is null && !LocalRequests.IsReminderCancellation(request) &&
                        google.HasCalendar && AssistantModels.CloudName(options.Kind) is not null)
                    {
                        if (!IsActive)
                        {
                            waitingForConsent = true;
                            return;
                        }
                        if (!AllowCalendarCloud(options))
                        {
                            job.Status = JobStatus.Cancelled;
                            runner.Record(job);
                            continue;
                        }
                        if (exiting || models.IsPaused || active is not null)
                            return;
                    }

                    if (returnTransfer)
                        await RunFileReturnAsync(job, options, request);
                    else if (transfer)
                        await RunFileTransferAsync(job, options);
                    else if (path is not null)
                        await RunFileRequestAsync(job, options, path, request);
                    else
                        await RunChatJobAsync(job, options);
                }
                catch (Exception error)
                {
                    if (exiting)
                        return;
                    SetProjectFailure(job, error);
                    runner.Record(job);
                }
                // A failed startup must not retry the same queued job indefinitely.
                if (!exiting && job.Status == JobStatus.Queued)
                {
                    job.Status = JobStatus.Failed;
                    runner.Record(job);
                }
            }
        }
        finally
        {
            drainingQueue = false;
            if (!exiting)
                Refresh();
            if (!waitingForConsent)
                ScheduleQueue();
        }
    }
}
