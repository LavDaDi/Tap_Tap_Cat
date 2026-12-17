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
using Microsoft.Win32;

namespace TapTapCat;

public partial class AssistantWindow : Window
{
    private readonly AssistantStore store;
    private readonly AssistantRunner runner;
    private readonly AssistantModels models;
    private readonly AssistantGoogle google;
    private readonly AssistantVoice voice;
    private readonly AssistantHotkeys hotkeys;
    private readonly List<AssistantJob> history;
    private readonly List<string> attachments = [];
    private string petName;
    private AssistantJob? selected;
    private AssistantJob? deletionTarget;
    private ToolCall? shownApproval;
    private CancellationTokenSource? active;
    private AssistantSetup? setup;
    private bool exiting;
    private bool changingSelection;

    internal static string L(string ru, string en) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? ru : en;

    internal AssistantWindow(AssistantStore store, AssistantRunner runner, AssistantModels models, AssistantGoogle google,
        AssistantVoice voice, AssistantHotkeys hotkeys, string petName)
    {
        this.store = store;
        this.runner = runner;
        this.models = models;
        this.google = google;
        this.voice = voice;
        this.hotkeys = hotkeys;
        this.petName = petName;
        InitializeComponent();
        Title = $"{petName} · Tap Tap Cat";
        HistoryTitle.Text = L("Поручения", "Tasks");
        NewButton.Content = L("Новое поручение", "New task");
        RemindersButton.Content = L("Напоминания", "Reminders");
        DeleteChatButton.Content = L("Удалить чат", "Delete chat");
        BackButton.Content = L("Назад", "Back");
        SetupButton.Content = L("Подключения", "Connections");
        SendButton.Content = L("Отправить", "Send");
        AttachButton.Content = L("Приложить файлы", "Attach files");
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
    }

    private ModelOptions Options => store.ReadSetting("model", new ModelOptions(), secret: true);

    internal void Present()
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Prompt.Focus();
    }

    internal void SetVoiceState(string text) => VoiceState.Text = text;

    internal void SetPetName(string name)
    {
        petName = name;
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
        State.Text = selected is null ? L("Что поручить питомцу?", "What would you like to delegate?") : selected.Status switch
        {
            JobStatus.Working => L("В работе", "Working"),
            JobStatus.Waiting => L("Ждёт ответа", "Waiting for input"),
            JobStatus.Approval => L("Ждёт подтверждения", "Awaiting confirmation"),
            JobStatus.Done => L("Готово", "Done"),
            JobStatus.Stopped => L("Остановлено", "Stopped"),
            JobStatus.Uncertain => L("Проверь результат в Google перед новым поручением", "Check the outcome in Google before retrying"),
            _ => L("Ошибка", "Failed")
        };
        Transcript.ItemsSource = selected is null
            ? new[] { L("Попробуй: поставь таймер на 30 минут", "Try: set a timer for 30 minutes") }
            : selected.Turns.Where(turn => turn.Role != "tool" && !string.IsNullOrWhiteSpace(turn.Text))
                .Select(turn => (turn.Role == "user" ? L("Ты", "You") : petName) + "\n" + turn.Text)
                .Concat(selected.Steps.Select(step => "· " + step)).ToArray();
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
            ApprovalText.Text = AssistantRunner.Review(shownApproval);
        bool busy = active is not null;
        DeleteChatButton.IsEnabled = CanDeleteChat;
        RefreshDeletePanel();
        RefreshReminderChoices(busy);
        StopButton.IsEnabled = busy;
        SendButton.IsEnabled = !busy && selected?.Status != JobStatus.Uncertain;
        SetupButton.IsEnabled = !busy;
        ApproveButton.IsEnabled = DeclineButton.IsEnabled = !busy;
        ResumeButton.Visibility = !busy && selected?.Status is JobStatus.Failed or JobStatus.Stopped or JobStatus.Uncertain
            ? Visibility.Visible : Visibility.Collapsed;
        if (selected?.Status == JobStatus.Uncertain)
            ResumeButton.Content = L("Проверил результат", "I checked the result");
        else
            ResumeButton.Content = L("Продолжить", "Resume");
        AttachmentNames.Text = string.Join(" · ", attachments.Select(Path.GetFileName));
        DataNotice.Text = Options.Kind == ModelKind.OpenAI
            ? L("OpenAI получит сообщения, текст прочитанных вложений и результаты инструментов этого поручения.",
                "OpenAI receives the messages, extracted attachment text, and tool results for this task.")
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
        new RemindersWindow(store) { Owner = this }.ShowDialog();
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
    private void AddFiles(IEnumerable<string> files)
    {
        foreach (string file in files.Where(AssistantFiles.Supports))
            if (!attachments.Contains(file, StringComparer.OrdinalIgnoreCase) && attachments.Count < 8)
                attachments.Add(file);
        Refresh();
    }
    private void ClearFiles(object sender, RoutedEventArgs e) { attachments.Clear(); Refresh(); }

    private async void Send(object sender, RoutedEventArgs e) => await SubmitAsync();
    private async void PromptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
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
        if (!cancelReminder && !AllowCloud(job, options))
            return;
        try
        {
            var imported = new List<JobFile>();
            if (!cancelReminder)
                foreach (string source in attachments)
                    imported.Add(AssistantFiles.Import(Path.Combine(store.Root, "Attachments", job.Id), source));
            AssistantRunner.SkipOutstanding(job);
            deletionTarget = null;
            job.Files.AddRange(imported);
            job.Turns.Add(new("user", text));
            if (selected is null)
            {
                selected = job;
                history.Insert(0, job);
                changingSelection = true;
                Jobs.Items.Refresh();
                Jobs.SelectedItem = job;
                changingSelection = false;
            }
            Prompt.Clear();
            if (!cancelReminder)
                attachments.Clear();
            await RunAsync(cancellation => runner.RunAsync(job, options, cancellation));
        }
        catch (Exception error)
        {
            VoiceState.Text = error.Message;
        }
    }

    private bool AllowCloud(AssistantJob job, ModelOptions options)
    {
        if (options.Kind != ModelKind.OpenAI)
            return true;
        var files = job.Files.Select(file => file.Name).Concat(attachments.Select(path => Path.GetFileName(path)));
        string sources = string.Join("\n", files);
        if (google.HasCalendar)
            sources += L("\nПо запросу: события основного календаря Google.", "\nIf requested: events from the primary Google Calendar.");
        if (string.IsNullOrWhiteSpace(sources))
            return true;
        return MessageBox.Show(this, L("Текст этих источников может быть передан OpenAI:\n", "Text from these sources may be sent to OpenAI:\n") + sources,
            "Tap Tap Cat", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    private async void Approve(object sender, RoutedEventArgs e)
    {
        if (selected is { } job && shownApproval is { } approval && active is null)
        {
            var options = Options;
            if (AllowCloud(job, options))
                await RunAsync(cancellation => runner.ApproveAsync(job, approval, options, cancellation));
        }
    }
    private void Decline(object sender, RoutedEventArgs e)
    {
        if (selected is not { } job)
            return;
        AssistantRunner.SkipOutstanding(job);
        job.Status = JobStatus.Waiting;
        job.Steps.Add(L("Действие отклонено.", "Action declined."));
        runner.Record(job);
    }
    private async void Resume(object sender, RoutedEventArgs e)
    {
        if (selected is not { } job || active is not null)
            return;
        if (job.Status == JobStatus.Uncertain)
        {
            AssistantRunner.SkipOutstanding(job);
            job.Status = JobStatus.Waiting;
            runner.Record(job);
            return;
        }
        var options = Options;
        if (AllowCloud(job, options))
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
        finally { active = null; Refresh(); }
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
}
