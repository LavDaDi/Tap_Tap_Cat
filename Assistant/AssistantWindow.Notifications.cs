using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace TapTapCat;

public partial class AssistantWindow
{
    private readonly HashSet<string> completedJobs = [];

    internal event Action<AssistantJob>? JobCompleted;

    private void InitializeCompletionNotifications()
    {
        completedJobs.UnionWith(history.Where(job => IsCompletion(job.Status)).Select(job => job.Id));
        TaskbarItemInfo = new TaskbarItemInfo();
        Activated += (_, _) => MarkVisibleCompletionRead();
        StateChanged += (_, _) => MarkVisibleCompletionRead();
        UpdateCompletionBadge();
    }

    internal void PresentJob(string id)
    {
        if (history.Find(job => job.Id == id) is not { } job)
            return;

        changingSelection = true;
        Jobs.SelectedItem = job;
        changingSelection = false;
        selected = job;
        deletionTarget = null;
        Refresh();
        Present();
        MarkVisibleCompletionRead();
    }

    private void TrackCompletion(AssistantJob job)
    {
        if (exiting)
            return;
        if (!IsCompletion(job.Status) || job.Status == JobStatus.Done && HasPlanStage(job))
        {
            completedJobs.Remove(job.Id);
            return;
        }
        if (!completedJobs.Add(job.Id))
            return;

        if (IsAssistantOpen && selected == job)
            return;

        job.UnreadCompletion = true;
        store.Save(job);
        UpdateCompletionBadge();
        JobCompleted?.Invoke(job);
    }

    internal bool IsAssistantOpen => IsVisible && WindowState != WindowState.Minimized;

    private static bool IsCompletion(JobStatus status) => status is JobStatus.Done or JobStatus.Failed;

    private bool IsReadingChat => IsAssistantOpen && IsActive;

    internal void ShowDueReminders(string text)
    {
        RefreshPetReminder();
        SetVoiceState(text);
    }

    private void MarkVisibleCompletionRead()
    {
        if (exiting || !IsReadingChat || selected is not { UnreadCompletion: true } job)
            return;

        job.UnreadCompletion = false;
        store.Save(job);
        UpdateCompletionBadge();
    }

    private void HideChat()
    {
        if (TaskbarItemInfo.Overlay is null)
            Hide();
        else
            WindowState = WindowState.Minimized;
    }

    internal void ShowUnreadCompletions()
    {
        if (TaskbarItemInfo.Overlay is null || IsVisible)
            return;

        bool activate = ShowActivated;
        ShowActivated = false;
        WindowState = WindowState.Minimized;
        Show();
        ShowActivated = activate;
    }

    private void UpdateCompletionBadge()
    {
        int count = history.Count(job => job.UnreadCompletion);
        TaskbarItemInfo.Description = count == 0 ? "" : L(
            $"Чаты с непрочитанными результатами: {count}",
            $"Chats with unread results: {count}");
        TaskbarItemInfo.Overlay = count == 0 ? null : DrawCompletionBadge(count);
    }

    private static DrawingImage DrawCompletionBadge(int count)
    {
        const double size = 16;
        var typeface = new Typeface(new System.Windows.Media.FontFamily("Segoe UI"),
            FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var label = new FormattedText(count > 9 ? "9+" : count.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, typeface,
            count > 9 ? 9 : 12, Brushes.White, 1);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawEllipse(Brushes.Crimson, null, new System.Windows.Point(size / 2, size / 2), size / 2, size / 2);
            context.DrawText(label, new System.Windows.Point((size - label.Width) / 2, (size - label.Height) / 2));
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
