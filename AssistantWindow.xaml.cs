using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    internal sealed record ChatLine(string Author, string Text, bool IsUser, SavedFileEdit? FileEdit = null, string[]? Details = null)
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
    private string petName;
    private PetSettings petAppearance = new();
    private AssistantJob? selected;
    private AssistantJob? deletionTarget;
    private ToolCall? shownApproval;
    private CancellationTokenSource? active;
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
        darkTheme = store.ReadSetting("darkTheme", false);
        InitializeComponent();
        InitializeCatAccess();
        SizeChanged += (_, _) => PlaceReview();
        Title = $"{petName} · Tap Tap Cat";
        HistoryTitle.Text = L("Поручения", "Tasks");
        NewButton.Content = L("Новое поручение", "New task");
        RemindersButton.Content = L("Напоминания", "Reminders");
        DeleteChatButton.Content = L("Удалить чат", "Delete chat");
        BackButton.Content = L("Назад", "Back");
        SetupButton.Content = L("Настройки", "Settings");
        PetSettingsItem.Header = L("Питомец и предпросмотр", "Pet and preview");
        PetSettingsItem.IsEnabled = openPetSettings is not null;
        ConnectionsItem.Header = L("Модель и подключения", "Model and connections");
        RefreshThemeButton();
        ExpandButton.Content = L("Развернуть", "Expand");
        PromptHint.Text = L("Напиши питомцу…", "Message your pet…");
        EmptyHeading.Text = L("Чем помочь?", "How can I help?");
        TimerExample.Content = L("Поставь таймер на 30 минут", "Set a timer for 30 minutes");
        ConnectModelButton.Content = L("Настроить модель", "Set up a model");
        PetHeading.Text = petName;
        SendButton.Content = L("Отправить", "Send");
        AttachButton.ToolTip = L("Приложить файлы", "Attach files");
        System.Windows.Automation.AutomationProperties.SetName(AttachButton, (string)AttachButton.ToolTip);
        ClearButton.Content = L("Убрать вложения", "Clear attachments");
        StopButton.Content = L("Остановить", "Stop");
        ResumeButton.Content = L("Продолжить", "Resume");
        ApproveButton.Content = L("Подтвердить действие", "Confirm action");
        DeclineButton.Content = L("Отклонить", "Decline");
        System.Windows.Automation.AutomationProperties.SetName(Prompt, L("Текст просьбы", "Request text"));
        history = store.LoadJobs();
        foreach (var job in history.Where(job => job.Status == JobStatus.Working))
        {
            job.Status = job.ExternalInProgress ? JobStatus.Uncertain : JobStatus.Stopped;
            job.ExternalInProgress = false;
            store.Save(job);
        }
        foreach (var job in history.Where(job => job.Status == JobStatus.Approval && IsProjectCommand(job.Pending)))
        {
            job.Pending = null;
            job.Status = JobStatus.Stopped;
            job.Turns.Add(new("assistant", L("Команда не запущена. Отправь просьбу заново.", "The command did not run. Send the request again.")));
            store.Save(job);
        }
        Jobs.ItemsSource = history;
        runner.Changed += OnJobChanged;
        Closing += (_, args) =>
        {
            if (!exiting)
            {
                args.Cancel = true;
                Hide();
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
            active?.Cancel();
        setup?.RefreshPauseState();
        SetVoiceState(models.IsPaused ? L("Помощник на паузе. Таймеры и напоминания доступны.",
            "The assistant is paused. Timers and reminders are available.") : "");
        Refresh();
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
                Width = Math.Min(1260, SystemParameters.WorkArea.Width);
                Height = Math.Min(760, SystemParameters.WorkArea.Height);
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
        Width = 420;
        Height = 505;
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
    }

    private void SetCompact(bool compact)
    {
        IsCompact = compact;
        MinWidth = compact ? 0 : 610;
        MinHeight = compact ? 0 : 480;
        ResizeMode = compact ? ResizeMode.NoResize : ResizeMode.CanResize;
        ChatPane.Margin = compact ? new Thickness(12) : new Thickness(22, 16, 22, 18);
        HistoryColumn.Width = new GridLength(compact ? 0 : 212);
        HistoryPane.Visibility = SetupButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ExpandButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ThemeButton.Visibility = ActiveModel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        PetReminder.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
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
            Hide();
            e.Handled = true;
        }
    }

    internal void SetPetAppearance(PetSettings settings)
    {
        petAppearance = settings;
        PetAvatar.ApplyAppearance(settings with { Edge = ScreenEdge.Right });
        SetPetName(settings.DisplayName);
    }

    internal void RefreshPetReminder()
    {
        if (!IsCompact)
            return;

        var reminder = store.ActiveReminders().FirstOrDefault();
        PetReminder.Text = reminder is null
            ? L("Нет предстоящих напоминаний", "No upcoming reminders")
            : $"{L("Ближайшее", "Next")} · {reminder.Due.LocalDateTime:g}\n{reminder.Title}";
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
        Close();
    }

    private void SelectJob(object sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || !IsLoaded)
            return;
        deletionTarget = null;
        selected = Jobs.SelectedItem as AssistantJob;
        Refresh();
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
    }

    private void Refresh()
    {
        if (exiting)
            return;
        RefreshPetReminder();
        State.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyChat.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        State.Text = selected is null ? L("Что поручить питомцу?", "What would you like to delegate?") : selected.Status switch
        {
            JobStatus.Working => workStage ?? L("В работе…", "Working…"),
            JobStatus.Waiting => L("Ждёт ответа", "Waiting for input"),
            JobStatus.Approval => L("Ждёт подтверждения", "Awaiting confirmation"),
            JobStatus.Done => L("Готово", "Done"),
            JobStatus.Stopped => L("Остановлено", "Stopped"),
            JobStatus.Uncertain => L("Проверь результат действия перед новым поручением", "Check the outcome before retrying"),
            _ => L("Ошибка", "Failed")
        };
        TaskDetails.Header = L("Общие детали чата", "Chat-wide details");
        TaskSteps.ItemsSource = null;
        TaskDetails.Visibility = Visibility.Collapsed;
        Transcript.ItemsSource = selected is null ? null : GetChatLines(selected);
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
        bool busy = active is not null;
        WorkProgress.Visibility = busy && selected?.Status == JobStatus.Working ? Visibility.Visible : Visibility.Collapsed;
        var options = Options;
        ChatTitle.Text = selected?.Title ?? "";
        ChatTitle.Visibility = selected is null || IsCompact ? Visibility.Collapsed : Visibility.Visible;
        ActiveModel.Text = options.Kind switch
        {
            ModelKind.Gemini => $"Google Gemini · {options.Model}",
            ModelKind.OpenAI => $"OpenAI · {options.Model}",
            ModelKind.Ollama => $"Ollama · {options.Model}",
            _ => L("Таймеры и напоминания", "Timers and reminders")
        };
        ConnectModelButton.Visibility = !models.IsPaused && options.Kind == ModelKind.None ? Visibility.Visible : Visibility.Collapsed;
        DeleteChatButton.IsEnabled = CanDeleteChat;
        DeleteChatButton.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshDeletePanel();
        RefreshReminderChoices(busy);
        StopButton.IsEnabled = busy;
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AttachmentNames.Visibility = ClearButton.Visibility;
        AttachButton.IsEnabled = !busy;
        SendButton.IsEnabled = !busy && selected?.Status != JobStatus.Uncertain;
        SetupButton.IsEnabled = !busy;
        RefreshEditableFile(busy, options);
        CatAccessPicker.IsEnabled = !busy;
        bool reviewingProjectCommand = projectCommandReview is { } review && review.Job == selected && shownApproval == review.Call;
        ApproveButton.IsEnabled = (!busy || reviewingProjectCommand) &&
            (!models.IsPaused || shownApproval?.Name == MoveProjectToDesktopTool);
        DeclineButton.IsEnabled = !busy || reviewingProjectCommand;
        ResumeButton.Visibility = !busy && !models.IsPaused &&
            (selected?.Status == JobStatus.Uncertain || EditablePath is null && (selected?.Status is JobStatus.Failed or JobStatus.Stopped))
            ? Visibility.Visible : Visibility.Collapsed;
        if (selected?.Status == JobStatus.Uncertain)
            ResumeButton.Content = L("Проверил результат", "I checked the result");
        else
            ResumeButton.Content = L("Продолжить", "Resume");
        AttachmentNames.Text = string.Join(" · ", attachments.Select(Path.GetFileName));
        DataNotice.Text = AssistantModels.CloudName(options.Kind) is { } provider
            ? L($"{provider} получит сообщения, текст прочитанных файлов и вложений, а также результаты инструментов.",
                $"{provider} receives messages, text from files and attachments it reads, and tool results.")
            : "";
        TranscriptScroll.ScrollToEnd();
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
            button.Click += (_, _) =>
            {
                if (selected == job && active is null)
                    runner.CancelReminderChoice(job, reminder);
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
        Jobs.Items.Refresh();
        changingSelection = false;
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
        if (active is not null)
            return;
        foreach (string file in files.Where(AssistantFiles.Supports))
            if (!attachments.Contains(file, StringComparer.OrdinalIgnoreCase) && attachments.Count < 8)
                attachments.Add(file);
        Refresh();
    }
    private void ClearFiles(object sender, RoutedEventArgs e) { attachments.Clear(); Refresh(); }

    private async void Send(object sender, RoutedEventArgs e) => await SubmitAsync();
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
        if (active is not null || text.Length == 0 || selected?.Status == JobStatus.Uncertain)
            return;
        var options = Options;
        var job = selected ?? new AssistantJob { Title = text[..Math.Min(text.Length, 90)] };
        bool cancelReminder = LocalRequests.IsReminderCancellation(text);
        if (!cancelReminder && EditablePath is { } path)
        {
            await SubmitFileRequestAsync(job, options, path, text);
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
            await RunAsync(cancellation => runner.RunAsync(job, options, cancellation));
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
                await RunAsync(cancellation => runner.ApproveAsync(job, approval, options, cancellation));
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
            job.Status = JobStatus.Waiting;
            runner.Record(job);
            return;
        }
        var options = Options;
        if (AllowCalendarCloud(options))
            await RunAsync(cancellation => runner.RunAsync(job, options, cancellation));
    }
    private void Stop(object sender, RoutedEventArgs e) => active?.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (active is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        Refresh();
        try { await work(cancellation.Token); }
        catch (Exception error) { VoiceState.Text = error.Message; }
        finally { active = null; workStage = null; Refresh(); }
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
        SetupButton.ContextMenu.PlacementTarget = SetupButton;
        SetupButton.ContextMenu.IsOpen = true;
    }

    private void OpenPetSettings(object sender, RoutedEventArgs e) => openPetSettings?.Invoke();

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        darkTheme = !darkTheme;
        DesktopTheme.Apply(darkTheme);
        store.WriteSetting("darkTheme", darkTheme);
        RefreshThemeButton();
    }

    private void RefreshThemeButton() => ThemeButton.Content = darkTheme
        ? L("Светлая тема", "Light theme") : L("Тёмная тема", "Dark theme");

    private void PlaceReview()
    {
        if (ReviewPane is null)
            return;
        bool show = EditablePath is not null;
        bool side = show && !IsCompact && ActualWidth >= 1010;
        ReviewColumn.Width = new GridLength(side ? 370 : 0);
        var target = side ? SideReview : InlineReview;
        var other = side ? InlineReview : SideReview;
        if (!ReferenceEquals(target.Content, ReviewPane))
        {
            other.Content = null;
            target.Content = ReviewPane;
        }
        ReviewPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ReviewScroll.MaxHeight = side ? double.PositiveInfinity : 360;
    }
}
