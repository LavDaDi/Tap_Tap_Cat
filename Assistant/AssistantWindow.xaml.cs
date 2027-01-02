using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;

namespace TapTapCat;

public partial class AssistantWindow : Window
{
    internal sealed record ChatLine(string Author, string Text, bool IsUser, SavedFileEdit? FileEdit = null, string[]? Details = null,
        string[]? TransferPaths = null)
    {
        public bool HasDetails => Details is not null;
        public string BackupDetails => FileEdit?.BackupPath is { } backup
            ? L($"Резервная копия — {backup}", $"Backup — {backup}") : "";
    }
    private readonly AssistantStore store;
    private readonly AssistantRunner runner;
    private readonly AssistantModels models;
    private readonly AssistantGoogle google;
    private readonly AssistantVoice voice;
    private readonly AssistantHotkeys hotkeys;
    private readonly Action? openPetSettings;
    private readonly List<AssistantJob> history;
    private readonly List<string> attachments = [];
    private readonly ObservableCollection<ChatLine> transcriptLines = [];
    private AssistantJob? transcriptJob;
    private double historyWidth;
    private bool historyHidden;
    private bool reviewHidden;
    private double panelDragStartWidth;
    private double reviewWidth;
    private string petName;
    private PetSettings petAppearance = new();
    private AssistantJob? selected;
    private AssistantJob? deletionTarget;
    private ToolCall? shownApproval;
    private CancellationTokenSource? active;
    private AssistantJob? activeJob;
    private string? stopRequest;
    private bool pauseRequested;
    private string? workStage;
    private AssistantSetup? setup;
    private bool exiting;
    private bool changingSelection;
    private Rect? fullBounds;
    private bool fullWasMaximized;
    private bool darkTheme;

    internal bool IsCompact { get; private set; }

    internal static string L(string ru, string en) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? ru : en;

    internal AssistantWindow(AssistantStore store, AssistantRunner runner, AssistantModels models, AssistantGoogle google,
        AssistantVoice voice, AssistantHotkeys hotkeys, string petName, Action? openPetSettings = null)
    {
        this.store = store;
        this.runner = runner;
        this.models = models;
        this.google = google;
        this.voice = voice;
        this.hotkeys = hotkeys;
        this.openPetSettings = openPetSettings;
        this.petName = petName;
        darkTheme = store.ReadSetting("darkTheme", true);
        historyWidth = ReadPanelWidth("historyWidth", 232);
        reviewWidth = ReadPanelWidth("reviewWidth", 312);
        historyHidden = store.ReadSetting("historyHidden", false);
        reviewHidden = store.ReadSetting("reviewHidden", false);
        DesktopTheme.Apply(darkTheme);
        InitializeComponent();
        TranscriptScroll.SizeChanged += (_, _) => SizeNewChat();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SourceInitialized += (_, _) => DesktopTheme.ApplyCaption(this, darkTheme);
        Transcript.ItemsSource = transcriptLines;
        HistoryDivider.ToolTip = L("Ширина списка поручений", "Task list width");
        ReviewDivider.ToolTip = L("Ширина панели деталей", "Details panel width");
        System.Windows.Automation.AutomationProperties.SetName(HistoryDivider, (string)HistoryDivider.ToolTip);
        System.Windows.Automation.AutomationProperties.SetName(ReviewDivider, (string)ReviewDivider.ToolTip);
        InitializeCatAccess();
        SizeChanged += (_, _) => PlaceReview();
        Title = $"{petName} · Tap Tap Cat";
        HistoryTitle.Text = L("Поручения", "Tasks");
        NewLabel.Text = L("Новое поручение", "New task");
        LabelIcon(QuickNewButton, NewLabel.Text);
        System.Windows.Automation.AutomationProperties.SetName(NewButton, NewLabel.Text);
        RemindersButton.Content = L("Напоминания", "Reminders");
        SemanticSearchButton.Content = L("Поиск по смыслу", "Semantic search");
        RecentTasksLabel.Text = L("Недавние", "Recent");
        DeleteChatButton.Content = L("Удалить чат", "Delete chat");
        BackButton.Content = L("Назад", "Back");
        InitializeAssistantLayout();
        CancelQueuedButton.Content = L("Убрать из очереди", "Remove from queue");
        EmptyHeading.Text = L("Чем помочь?", "How can I help?");
        TimerExample.Content = L("Поставь таймер на 30 минут", "Set a timer for 30 minutes");
        ConnectModelButton.Content = L("Настроить модель", "Set up a model");
        PetHeading.Text = petName;
        LabelIcon(SendButton, L("Отправить", "Send"));
        AttachButton.ToolTip = L("Приложить файлы", "Attach files");
        System.Windows.Automation.AutomationProperties.SetName(AttachButton, (string)AttachButton.ToolTip);
        LabelIcon(ClearButton, L("Убрать вложения", "Clear attachments"));
        ApproveButton.Content = L("Подтвердить", "Confirm");
        DeclineButton.Content = L("Отменить", "Cancel");
        System.Windows.Automation.AutomationProperties.SetName(Prompt, L("Текст просьбы", "Request text"));
        history = store.LoadJobs();
        foreach (var job in history.Where(job => job.Status != JobStatus.Working && job.Transfers.Any(receipt =>
                     receipt.Effects.Any(effect => effect.State is TransferEffectState.Applying or TransferEffectState.Returning))))
        {
            RecoverTransfer(job);
            store.Save(job);
        }
        foreach (var job in history.Where(job => job.Status == JobStatus.Working))
        {
            bool recoveredTransfer = RecoverTransfer(job);
            job.Status = job.ExternalInProgress && !recoveredTransfer ? JobStatus.Uncertain :
                job.ProjectCheckpoint is not null ? JobStatus.Paused : JobStatus.Stopped;
            job.ExternalInProgress = false;
            store.Save(job);
        }
        foreach (var job in history.Where(job => job.Status == JobStatus.Approval && IsProjectCommand(job.Pending)))
        {
            job.Pending = null;
            job.Status = job.ProjectCheckpoint is null ? JobStatus.Stopped : JobStatus.Paused;
            job.Turns.Add(new("assistant", job.ProjectCheckpoint is not null
                ? L("Команда ждала подтверждения и не была запущена. Нажми «Продолжить».",
                    "The command was awaiting approval and did not run. Select Resume.")
                : L("Команда не запущена. Отправь просьбу заново.", "The command did not run. Send the request again.")));
            store.Save(job);
        }
        foreach (var job in history.Where(job => job.ExecutionPlan is { AwaitingFileReview: true } && job.Status == JobStatus.Waiting))
        {
            job.Status = JobStatus.Stopped;
            store.Save(job);
        }
        Jobs.ItemsSource = history;
        InitializeCompletionNotifications();
        Activated += (_, _) => ScheduleQueue();
        runner.Changed += OnJobChanged;
        runner.Recording += RecordPlanProgress;
        runner.StageChanged += OnJobStageChanged;
        Closing += (_, args) =>
        {
            if (!exiting)
            {
                args.Cancel = true;
                HideChat();
            }
        };
        Refresh();
        if (models.IsPaused)
            RefreshPauseState();
    }

    private ModelOptions Options => models.IsPaused ? new() : store.ReadSetting("model", new ModelOptions(), secret: true);

    internal void RefreshPauseState()
    {
        if (models.IsPaused)
            RequestPause();
        setup?.RefreshPauseState();
        SetVoiceState(models.IsPaused ? L("Помощник на паузе. Таймеры и напоминания доступны.",
            "The assistant is paused. Timers and reminders are available.") : "");
        Refresh();
        ScheduleQueue();
    }

    internal void Present()
    {
        if (IsCompact)
        {
            SetCompact(false);
            if (fullBounds is { } bounds)
            {
                Left = bounds.Left;
                Top = bounds.Top;
                Width = bounds.Width;
                Height = bounds.Height;
            }
            else
            {
                Width = Math.Min(1400, SystemParameters.WorkArea.Width);
                Height = Math.Min(844, SystemParameters.WorkArea.Height);
                UpdateLayout();
                Native.CenterAssistant(new WindowInteropHelper(this).Handle);
            }
            if (fullWasMaximized)
                WindowState = WindowState.Maximized;
        }
        ShowAndFocus();
    }

    internal void PresentCompact(Action<nint> position)
    {
        if (!IsCompact && IsLoaded)
        {
            fullBounds = RestoreBounds;
            fullWasMaximized = WindowState == WindowState.Maximized;
        }

        WindowState = WindowState.Normal;
        SetCompact(true);
        Width = Math.Min(416, SystemParameters.WorkArea.Width);
        Height = Math.Min(592, SystemParameters.WorkArea.Height);
        ShowAndFocus(() => position(new WindowInteropHelper(this).Handle));
    }

    private void ShowAndFocus(Action? position = null)
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        if (position is not null)
        {
            UpdateLayout();
            position();
        }
        Activate();
        Prompt.Focus();
        ScheduleQueue();
    }

    private void SetCompact(bool compact)
    {
        IsCompact = compact;
        MinWidth = compact ? 0 : 610;
        MinHeight = compact ? 0 : 480;
        ResizeMode = compact ? ResizeMode.NoResize : ResizeMode.CanResize;
        ChatPane.Margin = compact ? new Thickness(16, 13, 16, 14) : new Thickness(24, 19, 24, 14);
        ChatTitle.FontSize = compact ? 19 : 27;
        SettingsLabel.Visibility = ModelPill.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ExpandButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void ExpandChat(object sender, RoutedEventArgs e) => Present();

    private void UseTimerExample(object sender, RoutedEventArgs e)
    {
        Prompt.Text = (string)TimerExample.Content;
        Prompt.CaretIndex = Prompt.Text.Length;
        Prompt.Focus();
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (IsCompact && e.Key == Key.Escape)
        {
            HideChat();
            e.Handled = true;
        }
    }

    internal void SetPetAppearance(PetSettings settings)
    {
        petAppearance = settings;
        PetAvatar.ApplyAppearance(settings with { Edge = ScreenEdge.Right });
        UpdateMessageAvatar(settings);
        SetPetName(settings.DisplayName);
    }

    internal void RefreshPetReminder()
    {
        if (!IsCompact)
        {
            PetReminder.Visibility = Visibility.Collapsed;
            AssistantSubtitle.Visibility = Visibility.Visible;
            return;
        }

        var reminder = store.ActiveReminders().FirstOrDefault();
        PetReminder.Visibility = reminder is null ? Visibility.Collapsed : Visibility.Visible;
        AssistantSubtitle.Visibility = reminder is null ? Visibility.Visible : Visibility.Collapsed;
        PetReminder.Text = reminder is null ? "" : $"{L("Ближайшее", "Next")} · {reminder.Due.LocalDateTime:g}\n{reminder.Title}";
    }

    internal void SetVoiceState(string text) => VoiceState.Text = text;

    internal void SetPetName(string name)
    {
        petName = name;
        PetHeading.Text = petName;
        Title = $"{petName} · Tap Tap Cat";
        Refresh();
    }

    internal void AddDictation(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        int start = Prompt.SelectionStart;
        Prompt.SelectedText = text.Trim() + " ";
        Prompt.CaretIndex = start + text.Trim().Length + 1;
        Prompt.Focus();
    }

    internal void Exit()
    {
        exiting = true;
        active?.Cancel();
        setup?.Close();
        runner.Changed -= OnJobChanged;
        runner.Recording -= RecordPlanProgress;
        runner.StageChanged -= OnJobStageChanged;
        Close();
    }

    private void SelectJob(object sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || !IsLoaded)
            return;
        deletionTarget = null;
        selected = Jobs.SelectedItem as AssistantJob;
        Refresh();
        MarkVisibleCompletionRead();
    }

    private void NewJob(object sender, RoutedEventArgs e)
    {
        Jobs.SelectedItem = null;
        selected = null;
        deletionTarget = null;
        attachments.Clear();
        newChatEditablePath = null;
        newChatEditProject = false;
        newChatFilePreferences = new();
        Prompt.Clear();
        Refresh();
        Prompt.Focus();
    }

    private void OnJobChanged(AssistantJob job)
    {
        if (job == selected)
            Refresh();
        TrackCompletion(job);
    }

    private void Refresh()
    {
        if (exiting)
            return;
        RefreshPetReminder();
        StatusBadge.Visibility = ChatHeaderRule.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyChat.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        if (selected is null)
            NewChatGraph.UpdateGraph(history.Count, darkTheme);
        State.Text = selected?.StatusLabel ?? "";
        TaskDetails.Header = L("Общие детали чата", "Chat-wide details");
        TaskSteps.ItemsSource = null;
        TaskDetails.Visibility = Visibility.Collapsed;
        RefreshTranscript();
        ResultButtons.Children.Clear();
        if (selected is not null)
        {
            foreach (var result in selected.Results)
                AddResult(result.Name, result.Path);
            foreach (string link in selected.Links.Where(AssistantGoogle.IsGoogleLink))
                AddResult(new Uri(link).Host, link);
        }
        shownApproval = selected?.Status == JobStatus.Approval ? selected.Pending : null;
        ApprovalPanel.Visibility = shownApproval is null ? Visibility.Collapsed : Visibility.Visible;
        if (shownApproval is not null)
            ApprovalText.Text = IsProjectCommand(shownApproval)
                ? projectCommandReview?.Description ?? "" : AssistantRunner.Review(shownApproval);
        RefreshTransferPresentation();
        bool busy = active is not null;
        RefreshWorkProgress();
        var options = Options;
        ChatTitle.Text = selected?.Title ?? "";
        ChatTitle.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        ActiveModel.Text = options.Kind switch
        {
            ModelKind.Gemini => $"Google Gemini · {options.Model}",
            ModelKind.OpenAI => $"OpenAI · {options.Model}",
            ModelKind.Ollama => $"Ollama · {options.Model}",
            _ => L("Таймеры и напоминания", "Timers and reminders")
        };
        ConnectionsSubtitle.Text = ActiveModel.Text;
        ModelIndicator.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, options.Kind == ModelKind.None ? "Muted" : "Plum");
        ConnectModelButton.Visibility = !models.IsPaused && options.Kind == ModelKind.None ? Visibility.Visible : Visibility.Collapsed;
        DeleteChatButton.IsEnabled = CanDeleteChat;
        DeleteChatButton.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshDeletePanel();
        RefreshReminderChoices(busy);
        bool workingInThisChat = busy && selected is not null && selected == activeJob;
        bool canClarify = selected is { ProjectCheckpoint: not null, Status: not JobStatus.Uncertain } &&
            (!busy || workingInThisChat);
        PromptHint.Text = canClarify ? L("Уточни поручение…", "Clarify the task…") : L("Напиши сообщение…", "Write a message…");
        LabelIcon(PauseTaskButton, pauseRequested ? L("Ставлю на паузу…", "Pausing…") : L("Пауза", "Pause"));
        PauseTaskButton.Visibility = workingInThisChat ? Visibility.Visible : Visibility.Collapsed;
        PauseTaskButton.IsEnabled = !pauseRequested && stopRequest is null;
        SendButton.Visibility = workingInThisChat ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AttachmentNames.Visibility = ClearButton.Visibility;
        bool draftAvailable = selected is null;
        LabelIcon(SendButton, draftAvailable && (busy || history.Any(job => job.Status == JobStatus.Queued))
            ? L("Добавить в очередь", "Add to queue") : L("Отправить", "Send"));
        AttachButton.IsEnabled = (!busy || draftAvailable) && selected?.Status != JobStatus.Queued;
        SendButton.IsEnabled = (!busy || draftAvailable) && selected?.Status is not (JobStatus.Uncertain or JobStatus.Queued);
        SetupButton.IsEnabled = !busy;
        RefreshEditableFile((busy && !draftAvailable) || selected?.Status == JobStatus.Queued, options);
        RefreshQueue();
        RefreshStatusBadge(busy);
        CatAccessPicker.IsEnabled = !busy;
        bool reviewingProjectCommand = projectCommandReview is { } review && review.Job == selected && shownApproval == review.Call;
        ApproveButton.IsEnabled = (!busy || reviewingProjectCommand) &&
            (!models.IsPaused || shownApproval?.Name == MoveProjectToDesktopTool);
        DeclineButton.IsEnabled = !busy || reviewingProjectCommand;
        ResumeButton.Visibility = !busy && !models.IsPaused &&
            (selected?.Status == JobStatus.Uncertain ||
             selected is { FileTransferStart: not null, Status: JobStatus.Failed or JobStatus.Stopped } ||
             selected is { ProjectCheckpoint: not null } recoverable && !projectPreviews.ContainsKey(recoverable.Id) ||
             EditablePath is null && (selected?.Status is JobStatus.Failed or JobStatus.Stopped))
            ? Visibility.Visible : Visibility.Collapsed;
        bool needsInspection = selected?.Status == JobStatus.Uncertain;
        ResumeLabel.Text = needsInspection ? L("Проверил результат", "I checked the result") : L("Продолжить поручение", "Resume task");
        LabelIcon(ResumeButton, ResumeLabel.Text);
        ResumeIcon.Data = System.Windows.Media.Geometry.Parse(needsInspection
            ? "M 1,7 L 5,11 L 13,3"
            : "M 1,7 H 13 M 8,2 L 13,7 L 8,12");
        AttachmentNames.Text = string.Join(" · ", attachments.Select(Path.GetFileName));
        DataNotice.Text = AssistantModels.CloudName(options.Kind) is { } provider
            ? L($"{provider} получит сообщения, текст прочитанных файлов и вложений, а также результаты инструментов.",
                $"{provider} receives messages, text from files and attachments it reads, and tool results.")
            : "";
        DataNotice.Visibility = DataNotice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshExecutionPlan(busy);
    }

    private void RefreshTranscript()
    {
        bool switched = transcriptJob != selected;
        bool follow = switched || TranscriptScroll.ScrollableHeight - TranscriptScroll.VerticalOffset <= 20;
        ChatLine[] lines = selected is null ? [] : GetChatLines(selected);
        int common = 0;
        while (!switched && common < transcriptLines.Count && common < lines.Length &&
            SameChatLine(transcriptLines[common], lines[common]))
            common++;
        if (common == transcriptLines.Count && common == lines.Length && !switched)
            return;

        transcriptJob = selected;
        while (transcriptLines.Count > common)
            transcriptLines.RemoveAt(transcriptLines.Count - 1);
        for (int index = common; index < lines.Length; index++)
            transcriptLines.Add(lines[index]);
        if (follow)
            TranscriptScroll.ScrollToEnd();
    }

    private static bool SameChatLine(ChatLine current, ChatLine next) =>
        (current with { Details = null, TransferPaths = null }) == (next with { Details = null, TransferPaths = null }) &&
        SameEntries(current.Details, next.Details) && SameEntries(current.TransferPaths, next.TransferPaths);

    private static bool SameEntries(string[]? first, string[]? second) =>
        first == second || first is not null && second is not null && first.SequenceEqual(second);

    private void PromptMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var wheel = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent };
        TranscriptScroll.RaiseEvent(wheel);
        e.Handled = true;
    }

    private bool CanDeleteChat => active is null &&
        selected is { Status: not (JobStatus.Working or JobStatus.Uncertain), ExternalInProgress: false };

    private void RefreshReminderChoices(bool busy)
    {
        ReminderChoices.Children.Clear();
        if (selected is not { ChoosingReminder: true } job)
            return;
        foreach (var reminder in store.ActiveReminders(job.Id))
        {
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = L("Отменить", "Cancel") + $" «{reminder.Title}» · {reminder.Due.ToLocalTime():g}",
                    TextWrapping = TextWrapping.Wrap
                },
                IsEnabled = !busy,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 6, 6)
            };
            button.Click += async (_, _) =>
            {
                if (selected == job && active is null)
                {
                    int? stage = HasPlanStage(job) ? job.ExecutionPlan!.Completed : null;
                    runner.CancelReminderChoice(job, reminder);
                    await ContinueAfterPlanStageAsync(job, stage);
                }
            };
            ReminderChoices.Children.Add(button);
        }
        if (ReminderChoices.Children.Count == 0)
            ReminderChoices.Children.Add(new TextBlock
            {
                Text = L("В этом чате больше нет активных напоминаний.", "No active reminders remain in this chat.")
            });
    }

    private void OpenReminders(object sender, RoutedEventArgs e)
    {
        new RemindersWindow(store, petAppearance) { Owner = this }.ShowDialog();
        Refresh();
    }

    private void ReviewDeleteChat(object sender, RoutedEventArgs e)
    {
        if (!CanDeleteChat)
            return;
        deletionTarget = selected;
        Refresh();
        BackButton.Focus();
    }

    private void RefreshDeletePanel()
    {
        if (deletionTarget is not { } target || target != selected || !CanDeleteChat)
        {
            DeletePanel.Visibility = Visibility.Collapsed;
            return;
        }

        int count = store.ActiveReminders(target.Id).Count;
        DeletePanel.Visibility = Visibility.Visible;
        DeleteText.Text = count > 0
            ? L($"Удалить чат «{target.Title}»? Активных напоминаний: {count}.",
                $"Delete chat “{target.Title}”? Active reminders: {count}.")
            : L($"Удалить чат «{target.Title}»?", $"Delete chat “{target.Title}”?");
        KeepRemindersButton.Content = count > 0
            ? L("Удалить чат и сохранить напоминания", "Delete chat and keep reminders")
            : L("Удалить чат", "Delete chat");
        CancelRemindersButton.Content = L("Удалить чат и отменить напоминания", "Delete chat and cancel reminders");
        CancelRemindersButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DeleteChatKeepingReminders(object sender, RoutedEventArgs e) => DeleteChat(cancelReminders: false);
    private void DeleteChatCancellingReminders(object sender, RoutedEventArgs e) => DeleteChat(cancelReminders: true);
    private void DismissDeleteChat(object sender, RoutedEventArgs e)
    {
        deletionTarget = null;
        Refresh();
        DeleteChatButton.Focus();
    }

    private void DeleteChat(bool cancelReminders)
    {
        if (!CanDeleteChat || deletionTarget is not { } target || target != selected)
            return;
        if (!store.DeleteJob(target.Id, cancelReminders))
            return;

        filePreviews.Remove(target.Id);
        projectPreviews.Remove(target.Id);
        changingSelection = true;
        history.Remove(target);
        completedJobs.Remove(target.Id);
        Jobs.Items.Refresh();
        changingSelection = false;
        UpdateCompletionBadge();
        NewJob(this, new RoutedEventArgs());
        VoiceState.Text = L("Чат удалён.", "Chat deleted.");
    }

    private void AddResult(string label, string path)
    {
        var link = new Button { Content = label, ToolTip = path, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception error) { VoiceState.Text = error.Message; }
        };
        ResultButtons.Children.Add(link);
    }

    private void ChooseFiles(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Multiselect = true, Filter = "TXT, Markdown, CSV, DOCX, PDF|*.txt;*.md;*.csv;*.docx;*.pdf" };
        if (picker.ShowDialog(this) == true)
            AddFiles(picker.FileNames);
    }
    private void DropFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            AddFiles(files);
    }
    internal void AddFiles(IEnumerable<string> files)
    {
        if (selected is not null && active is not null || selected?.Status == JobStatus.Queued)
            return;
        foreach (string file in files.Where(AssistantFiles.Supports))
            if (!attachments.Contains(file, StringComparer.OrdinalIgnoreCase) && attachments.Count < 8)
                attachments.Add(file);
        Refresh();
    }
    private void ClearFiles(object sender, RoutedEventArgs e) { attachments.Clear(); Refresh(); }

    private static void LabelIcon(Button button, string label)
    {
        button.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
    }

    private async void Send(object sender, RoutedEventArgs e)
    {
        if (active is not null && selected is not null)
            return;
        Prompt.Focus();
        await SubmitAsync();
    }
    private async void PromptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            e.Handled = true;
            await SubmitAsync();
        }
    }

    private async Task SubmitAsync()
    {
        string text = Prompt.Text.Trim();
        bool cancelPlan = IsPlanCancellation(text);
        if (cancelPlan || IsStopRequest(text))
        {
            StopByRequest(text, cancelPlan);
            return;
        }
        if (text.Length > 0 && active is null && selected?.Status is not (JobStatus.Uncertain or JobStatus.Queued) &&
            (selected is null ? newChatPlanningEnabled : selected.PlanningEnabled && !HasPlanStage(selected)) &&
            !(selected is null && history.Any(job => job.Status == JobStatus.Queued)))
        {
            try
            {
                await SubmitPlanningRequestAsync(selected ?? new AssistantJob { Title = text[..Math.Min(text.Length, 90)] }, Options, text);
            }
            catch (Exception error) { VoiceState.Text = error.Message; }
            return;
        }
        var planJob = selected is { } current && HasPlanStage(current) ? current : null;
        int? previousStage = planJob?.ExecutionPlan?.Completed;
        bool newTransfer = IsFileTransferRequest(text) ||
            selected is { FileTransferStart: null, FileReturnStart: null } transferJob &&
            LastActiveTransfer(transferJob) is not null && ReadVersionRequest(text) is not null;
        bool returnTransfer = IsFileReturnRequest(text) || (!newTransfer && selected?.FileReturnStart is not null);
        if (text.Length > 0 && !newTransfer && !returnTransfer && !LocalRequests.IsReminderCancellation(text) &&
            selected is { ProjectCheckpoint: { } checkpoint, Status: not JobStatus.Uncertain } jobToClarify &&
            (active is null || jobToClarify == activeJob))
        {
            await SaveProjectClarificationAsync(jobToClarify, checkpoint, text);
            await ContinueAfterPlanStageAsync(jobToClarify, previousStage);
            return;
        }
        if (text.Length == 0 || selected?.Status is JobStatus.Uncertain or JobStatus.Queued)
            return;
        if (selected is null && (active is not null || history.Any(job => job.Status == JobStatus.Queued)))
        {
            QueueNewJob(text);
            return;
        }
        if (active is not null)
            return;
        var options = Options;
        var job = selected ?? new AssistantJob { Title = text[..Math.Min(text.Length, 90)] };
        bool cancelReminder = LocalRequests.IsReminderCancellation(text);
        if (!cancelReminder && returnTransfer)
        {
            await SubmitFileReturnAsync(job, options, text);
            await ContinueAfterPlanStageAsync(job, previousStage);
            return;
        }
        if (!cancelReminder && (newTransfer || job.FileTransferStart is not null))
        {
            await SubmitFileTransferAsync(job, options, text);
            await ContinueAfterPlanStageAsync(job, previousStage);
            return;
        }
        if (!cancelReminder && EditablePath is { } path)
        {
            await SubmitFileRequestAsync(job, options, path, text);
            await ContinueAfterPlanStageAsync(job, previousStage);
            return;
        }
        if (!cancelReminder && !AllowCalendarCloud(options))
            return;
        try
        {
            if (!cancelReminder)
                ImportAttachments(job);
            AssistantRunner.SkipOutstanding(job);
            deletionTarget = null;
            job.Turns.Add(new("user", text));
            SelectNewJob(job);
            Prompt.Clear();
            VoiceState.Text = "";
            if (!cancelReminder)
                attachments.Clear();
            await RunChatJobAsync(job, options);
            await ContinueAfterPlanStageAsync(job, previousStage);
        }
        catch (Exception error)
        {
            VoiceState.Text = error.Message;
        }
    }

    private void SelectNewJob(AssistantJob job)
    {
        if (selected is not null)
            return;
        job.EditablePath = newChatEditablePath;
        job.EditProject = newChatEditProject;
        job.FilePreferences = newChatFilePreferences;
        job.PlanningEnabled = newChatPlanningEnabled;
        job.PlanAutoApprove = newChatPlanAutoApprove;
        selected = job;
        history.Insert(0, job);
        changingSelection = true;
        Jobs.Items.Refresh();
        Jobs.SelectedItem = job;
        changingSelection = false;
        newChatEditablePath = null;
        newChatEditProject = false;
        newChatFilePreferences = new();
    }

    private void ImportAttachments(AssistantJob job)
    {
        var imported = attachments.Select(source => AssistantFiles.Import(Path.Combine(store.Root, "Attachments", job.Id), source)).ToArray();
        job.Files.AddRange(imported);
    }

    private bool AllowCalendarCloud(ModelOptions options)
    {
        if (!google.HasCalendar || AssistantModels.CloudName(options.Kind) is not { } provider)
            return true;
        return new CloudConsentWindow(this, provider,
            L("По запросу: события основного календаря Google.", "If requested: events from the primary Google Calendar.")).ShowDialog() == true;
    }

    private async void Approve(object sender, RoutedEventArgs e)
    {
        if (ResolveProjectCommand(approved: true))
            return;
        if (selected is { } job && shownApproval is { } approval && active is null && !models.IsPaused)
        {
            var options = Options;
            if (AllowCalendarCloud(options))
            {
                int? stage = HasPlanStage(job) ? job.ExecutionPlan!.Completed : null;
                await RunAsync(cancellation => runner.ApproveAsync(job, approval, options, cancellation, PlanStageContext(job)));
                await ContinueAfterPlanStageAsync(job, stage);
            }
        }
    }
    private void Decline(object sender, RoutedEventArgs e)
    {
        if (ResolveProjectCommand(approved: false))
            return;
        if (active is not null || selected is not { } job)
            return;
        AssistantRunner.SkipOutstanding(job);
        job.Status = JobStatus.Waiting;
        job.AddStep(L("Действие отклонено.", "Action declined."));
        runner.Record(job);
    }
    private async void Resume(object sender, RoutedEventArgs e)
    {
        if (selected is not { } job || active is not null || models.IsPaused)
            return;
        if (job.Status == JobStatus.Uncertain)
        {
            AssistantRunner.SkipOutstanding(job);
            job.ProjectCheckpoint = null;
            job.ExternalInProgress = false;
            job.Status = JobStatus.Waiting;
            runner.Record(job);
            return;
        }
        var options = Options;
        int? stage = HasPlanStage(job) ? job.ExecutionPlan!.Completed : null;
        if (job.FileTransferStart is not null)
        {
            await RunFileTransferAsync(job, options);
            await ContinueAfterPlanStageAsync(job, stage);
            return;
        }
        if (job is { Status: JobStatus.Failed, ProjectCheckpoint: { } failed } &&
            LocalFileTransfer.Parse(failed.Request, job.EditProject ? job.EditablePath : null) is not null)
        {
            await SubmitFileTransferAsync(job, options, failed.Request);
            await ContinueAfterPlanStageAsync(job, stage);
            return;
        }
        if (job.ProjectCheckpoint is not null)
        {
            if (options.Kind == ModelKind.None)
                VoiceState.Text = L("Подключи модель, чтобы продолжить поручение.", "Connect a model to resume the task.");
            else
                await RunAsync(cancellation => ResumeProjectAsync(job, options, cancellation));
            await ContinueAfterPlanStageAsync(job, stage);
            return;
        }
        if (AllowCalendarCloud(options))
        {
            await RunChatJobAsync(job, options);
            await ContinueAfterPlanStageAsync(job, stage);
        }
    }
    private static bool IsStopRequest(string text) => Regex.IsMatch(text,
        @"^(?:пожалуйста,?\s+|please\s+)?(?:стоп|(?:останови(?:ть)?|прекрати|отмени)(?:\s+(?:(?:это|текущее)\s+)?(?:поручение|выполнение|работу|действия|выполнение поручения))?|stop(?:\s+(?:the |this |current )?(?:task|work|actions))?|cancel\s+(?:the |this |current )?task)(?:,? пожалуйста)?[.!]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsPlanCancellation(string text) => Regex.IsMatch(text,
        @"^(?:(?:пожалуйста|котик|please)[, ]+)?(?:(?:отмен(?:а|ы)\s+(?:всего\s+)?плана|(?:отмени(?:ть)?|останови(?:ть)?|прекрати(?:ть)?)\s+(?:(?:этот|текущий|весь)\s+)?план|(?:stop|cancel)\s+(?:(?:the|this|current)\s+)?plan))(?:,?\s+пожалуйста)?[.!?]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private void StopByRequest(string text, bool planOnly)
    {
        if (planOnly && selected?.ExecutionPlan is not { IsClosed: false })
        {
            Prompt.Clear();
            VoiceState.Text = L("В этом чате нет активного плана.", "This chat has no active plan.");
            return;
        }
        if (selected is { Status: JobStatus.Queued })
        {
            Prompt.Clear();
            if (planOnly)
            {
                FinishStopRequest(selected, text);
                ScheduleQueue();
            }
            else
                CancelQueued(this, new RoutedEventArgs());
            return;
        }
        if (active is not null && selected is { } running && running == activeJob)
        {
            Prompt.Clear();
            stopRequest = text;
            active.Cancel();
            Refresh();
            return;
        }
        if (selected is { } job && (planOnly || active is null && job.Status != JobStatus.Uncertain &&
            (job.ProjectCheckpoint is not null || job.FileTransferStart is not null || job.FileReturnStart is not null ||
             job.Status == JobStatus.Approval ||
             projectPreviews.ContainsKey(job.Id) || filePreviews.ContainsKey(job.Id) ||
             job is { ExecutionPlan.IsClosed: false })))
        {
            Prompt.Clear();
            FinishStopRequest(job, text);
            return;
        }
        VoiceState.Text = L("В этом чате нет поручения, которое можно остановить.",
            "There is no task to stop in this chat.");
    }

    private void FinishStopRequest(AssistantJob job, string text)
    {
        AssistantRunner.SkipOutstanding(job);
        job.ProjectCheckpoint = null;
        job.FileTransferStart = null;
        job.FileReturnStart = null;
        job.TransferSearch = null;
        job.PendingTransferSelection = null;
        job.RestoreFileLayout = false;
        bool cancelledPlan = job.ExecutionPlan is { IsClosed: false };
        if (cancelledPlan && job.ExecutionPlan is { } plan)
        {
            plan.Cancelled = true;
            plan.Approved = false;
            plan.ActiveTurn = null;
            plan.AwaitingFileReview = false;
        }
        projectPreviews.Remove(job.Id);
        filePreviews.Remove(job.Id);
        job.Turns.Add(new("user", text));
        if (job.Status != JobStatus.Uncertain)
            job.Status = JobStatus.Cancelled;
        string stopped = cancelledPlan ? L("План отменён.", "Plan cancelled.") : L("Поручение остановлено.", "Task stopped.");
        if (job.Status == JobStatus.Uncertain)
            stopped += " " + L("Проверь результат прерванного действия.", "Check the result of the interrupted action.");
        job.Turns.Add(new("assistant", stopped));
        runner.Record(job);
    }

    private void PauseTask(object sender, RoutedEventArgs e)
    {
        Prompt.Focus();
        RequestPause();
    }

    private async Task RunAsync(Func<CancellationToken, Task> work, AssistantJob? job = null)
    {
        if (active is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        activeJob = job ?? selected;
        Refresh();
        try { await work(cancellation.Token); }
        catch (Exception error) { VoiceState.Text = error.Message; }
        finally
        {
            var stoppedJob = activeJob;
            string? request = stopRequest;
            active = null;
            activeJob = null;
            stopRequest = null;
            workStage = null;
            pauseRequested = false;
            if (request is not null && stoppedJob is not null)
                FinishStopRequest(stoppedJob, request);
            Refresh();
            ScheduleQueue();
        }
    }

    private void OpenSetup(object sender, RoutedEventArgs e)
    {
        if (setup is null)
        {
            setup = new AssistantSetup(store, models, google, voice, hotkeys) { Owner = this };
            setup.Closed += (_, _) => { setup = null; Refresh(); };
            setup.Show();
        }
        setup.Activate();
    }

    private void OpenSettingsMenu(object sender, RoutedEventArgs e)
    {
        var menu = SetupButton.ContextMenu;
        menu.PlacementTarget = SetupButton;
        menu.HorizontalOffset = SetupButton.ActualWidth - menu.Width;
        menu.IsOpen = true;
    }

    private void OpenPetSettings(object sender, RoutedEventArgs e) => openPetSettings?.Invoke();

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        darkTheme = !darkTheme;
        DesktopTheme.Apply(darkTheme);
        DesktopTheme.ApplyCaption(this, darkTheme);
        store.WriteSetting("darkTheme", darkTheme);
        RefreshThemeButton();
        NewChatGraph.UpdateGraph(history.Count, darkTheme);
    }

    private void PlaceReview()
    {
        if (ReviewPane is null)
            return;
        bool showEdits = EditablePath is not null;
        const double minimumHistory = 166, minimumChat = 340, minimumReview = 238;
        double width = double.IsFinite(ActualWidth) && ActualWidth > 0 ? ActualWidth : Width;
        bool wide = !IsCompact && width >= 1010;
        bool showTransfer = wide && CurrentTransfer is not null;
        bool showHistory = !IsCompact && !historyHidden;
        bool showReview = (IsCompact || !reviewHidden) && (showEdits || showTransfer);
        bool side = wide && showReview;
        TransferDetailsPane.Visibility = showTransfer ? Visibility.Visible : Visibility.Collapsed;
        EditReviewLayout.Visibility = showTransfer ? Visibility.Collapsed : Visibility.Visible;
        HistoryPane.Visibility = HistoryDivider.Visibility = showHistory ? Visibility.Visible : Visibility.Collapsed;
        ToggleHistoryButton.Visibility = IsCompact ? Visibility.Collapsed : Visibility.Visible;
        QuickNewButton.Visibility = !IsCompact && historyHidden ? Visibility.Visible : Visibility.Collapsed;
        ToggleReviewButton.Visibility = !IsCompact && (showEdits || showTransfer) ? Visibility.Visible : Visibility.Collapsed;
        HistoryChevron.ScaleX = historyHidden ? 1 : -1;
        ReviewChevron.ScaleX = reviewHidden ? -1 : 1;
        LabelIcon(ToggleHistoryButton, historyHidden ? L("Показать поручения", "Show tasks") : L("Скрыть поручения", "Hide tasks"));
        LabelIcon(ToggleReviewButton, reviewHidden ? L("Показать детали", "Show details") : L("Скрыть детали", "Hide details"));
        ReviewDivider.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        Prompt.MaxHeight = Math.Clamp(ActualHeight * 0.27, 110, 250);
        double available = width - minimumChat - 16 - (side ? 16 : 8);
        double history = !showHistory ? 0 : Math.Clamp(historyWidth, minimumHistory,
            Math.Max(minimumHistory, available - (side ? minimumReview : 0)));
        double review = side ? Math.Clamp(reviewWidth, minimumReview, Math.Max(minimumReview, available - history)) : 0;
        ChatColumn.MinWidth = IsCompact ? 0 : minimumChat;
        HistoryColumn.MinWidth = showHistory ? minimumHistory : 0;
        HistoryColumn.MaxWidth = showHistory ? Math.Max(minimumHistory, available - review) : 0;
        HistoryColumn.Width = new GridLength(history);
        ReviewColumn.MinWidth = side ? minimumReview : 0;
        ReviewColumn.MaxWidth = side ? Math.Max(minimumReview, available - history) : 0;
        ReviewColumn.Width = new GridLength(review);
        var target = side ? SideReview : InlineReview;
        var other = side ? InlineReview : SideReview;
        if (!ReferenceEquals(target.Content, ReviewPane))
        {
            other.Content = null;
            target.Content = ReviewPane;
        }
        ReviewPane.Visibility = showReview ? Visibility.Visible : Visibility.Collapsed;
        ReviewScroll.MaxHeight = side ? double.PositiveInfinity : 360;
    }

    private void SizeNewChat()
    {
        double height = TranscriptScroll.ActualHeight;
        EmptyChat.MinHeight = Math.Max(0, height - 2);
        NewChatGraph.Height = Math.Clamp(height * 0.71, 72, 410);
    }

    private void ToggleHistory(object sender, RoutedEventArgs e)
    {
        historyHidden = !historyHidden;
        store.WriteSetting("historyHidden", historyHidden);
        PlaceReview();
    }

    private void ToggleReview(object sender, RoutedEventArgs e)
    {
        reviewHidden = !reviewHidden;
        store.WriteSetting("reviewHidden", reviewHidden);
        PlaceReview();
    }

    private double ReadPanelWidth(string setting, double fallback)
    {
        double width = store.ReadSetting(setting, fallback);
        return double.IsFinite(width) && width > 0 ? width : fallback;
    }

    private void BeginPanelDrag(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        panelDragStartWidth = (sender == HistoryDivider ? HistoryColumn : ReviewColumn).ActualWidth;
    }

    private void FinishPanelDrag(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (e.Canceled || sender is not GridSplitter divider)
            return;

        bool history = divider == HistoryDivider;
        var column = history ? HistoryColumn : ReviewColumn;
        double delta = e.HorizontalChange / System.Windows.Media.VisualTreeHelper.GetDpi(divider).DpiScaleX;
        double requestedWidth = panelDragStartWidth + (history ? delta : -delta);
        const double collapseOvershoot = 28;
        if (panelDragStartWidth > 0 && requestedWidth <= column.MinWidth - collapseOvershoot)
        {
            if (history)
                ToggleHistory(divider, e);
            else
                ToggleReview(divider, e);
            return;
        }
        SavePanelSize(divider);
    }

    private void SavePanelSizeKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right)
            SavePanelSize(sender);
    }

    private void SavePanelSize(object divider)
    {
        if (divider == HistoryDivider)
        {
            historyWidth = HistoryColumn.Width.Value;
            store.WriteSetting("historyWidth", historyWidth);
        }
        else
        {
            reviewWidth = ReviewColumn.Width.Value;
            store.WriteSetting("reviewWidth", reviewWidth);
        }
        PlaceReview();
    }
}
