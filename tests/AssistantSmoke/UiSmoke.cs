using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TapTapCat;

internal static class UiSmoke
{
    internal static void Run(string root)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/TapTapCat;component/Desktop/PetTheme.xaml")
            });
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                try
                {
                    CheckWorkplaceEditing(root);
                    if (Environment.GetCommandLineArgs().Contains("--studio-desktop")) await CheckDesktopRestore(root);
                    using var store = new AssistantStore(root);
                    store.WriteSetting("darkTheme", false);
                    var chatApi = new FakeApi(ModelKind.Gemini);
                    using var http = new HttpClient(chatApi);
                    var cat = new CatWindow();
                    using var hotkeys = new AssistantHotkeys(new WindowInteropHelper(cat).EnsureHandle(), () => { }, _ => { });
                    var google = new AssistantGoogle(http, store);
                    var models = new AssistantModels(http);
                    var runner = new AssistantRunner(store, models, google, TimeProvider.System, TimeZoneInfo.Local);
                    var pet = CheckPetSettings(root);
                    CheckCustomAvatar(root, cat);
                    var window = new AssistantWindow(store, runner, models, google, new AssistantVoice(root), hotkeys, pet.DisplayName);
                    window.SetPetAppearance(pet);
                    window.PresentCompact(_ => { });
                    window.UpdateLayout();
                    var constellation = (ChatConstellation)window.FindName("NewChatGraph");
                    if (!constellation.IsVisible || constellation.ChatCount != 0)
                        throw new InvalidOperationException("The new chat must begin with the constellation seed.");
                    if (!window.IsCompact || !window.IsVisible || !((Button)window.FindName("SetupButton")).IsVisible ||
                        ((TextBlock)window.FindName("PetHeading")).Text != pet.DisplayName ||
                        ((CatSprite)window.FindName("PetAvatar")).FindName("KroshModel") is not FrameworkElement { IsVisible: true })
                        throw new InvalidOperationException("The mini-chat did not open with the pet's avatar and name.");
                    var prompt = (TextBox)window.FindName("Prompt");
                    prompt.Text = "поставь таймер на 30 минут";
                    ((Button)window.FindName("SendButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var jobs = store.LoadJobs();
                    if (jobs.Count != 1 || jobs[0].Status != JobStatus.Done || prompt.Text.Length != 0)
                        throw new InvalidOperationException("The WPF Send button did not execute the typed timer.");
                    if (!((TextBlock)window.FindName("PetReminder")).Text.Contains(store.ActiveReminders().First().Title))
                        throw new InvalidOperationException("The mini-chat did not display the upcoming timer.");
                    window.UpdateLayout();
                    SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "pet-mini-chat-smoke.png");
                    prompt.Text = "черновик";
                    Click(window, "ExpandButton");
                    if (window.IsCompact || prompt.Text != "черновик" ||
                        ((ListBox)window.FindName("Jobs")).SelectedItem is not AssistantJob selected || selected.Id != jobs[0].Id)
                        throw new InvalidOperationException("Expanding mini-chat must preserve the draft and active conversation.");
                    window.UpdateLayout();
                    SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "pet-full-chat-smoke.png");
                    prompt.Clear();
                    window.SetPetName("Пушок");
                    var transcript = (ItemsControl)window.FindName("Transcript");
                    if (!window.Title.StartsWith("Пушок", StringComparison.Ordinal) ||
                        !transcript.Items.OfType<AssistantWindow.ChatLine>().Any(line => line.Author == "Пушок"))
                        throw new InvalidOperationException("The assistant did not update its display name.");
                    window.AddDictation("проверь отчёт");
                    if (!prompt.Text.Contains("проверь отчёт") || store.LoadJobs().Count != 1)
                        throw new InvalidOperationException("Dictation must fill the editable draft without sending.");

                    prompt.Text = "убери это напоминание";
                    Click(window, "SendButton");
                    if (store.ActiveReminders().Count != 0)
                        throw new InvalidOperationException("The typed cancellation did not reach the reminder store.");
                    prompt.Text = "напомни через 25 минут открыть отчёт";
                    Click(window, "SendButton");
                    Click(window, "DeleteChatButton");
                    Click(window, "BackButton");
                    if (store.LoadJobs().Count != 1 || store.ActiveReminders().Count != 1)
                        throw new InvalidOperationException("Backing out of the delete panel changed the chat or reminder.");
                    Click(window, "DeleteChatButton");
                    Click(window, "KeepRemindersButton");
                    if (store.LoadJobs().Count != 0 || store.ActiveReminders() is not [{ JobId: null }])
                        throw new InvalidOperationException("The keep-reminders button did not detach the reminder.");
                    if (!constellation.IsVisible || constellation.ChatCount != 0)
                        throw new InvalidOperationException("Deleting the chat must remove its node from the constellation.");

                    var reminders = new RemindersWindow(store, pet) { Owner = window };
                    reminders.Loaded += (_, _) =>
                    {
                        ((ListBox)reminders.FindName("ReminderList")).SelectedIndex = 0;
                        reminders.UpdateLayout();
                        SaveImage(reminders, (int)reminders.ActualWidth, (int)reminders.ActualHeight, "pet-reminders-smoke.png");
                        Click(reminders, "CancelButton");
                        reminders.Close();
                    };
                    reminders.ShowDialog();
                    if (store.ActiveReminders().Count != 0)
                        throw new InvalidOperationException("The global reminders window did not cancel the detached reminder.");

                    var notice = new FocusNotice(pet, "Открыть отчёт");
                    notice.Show();
                    notice.UpdateLayout();
                    SaveImage(notice, (int)notice.ActualWidth, (int)notice.ActualHeight, "pet-notice-smoke.png");
                    notice.Close();

                    using var setupHttp = new HttpClient(new LocalSetupApi());
                    var setupModels = new AssistantModels(setupHttp, () => 12UL * (ulong)OllamaLocal.GiB);
                    var setup = new AssistantSetup(store, setupModels, google, new AssistantVoice(root), hotkeys) { Owner = window };
                    setup.Show();
                    var provider = (ComboBox)setup.FindName("Provider");
                    provider.SelectedIndex = (int)ModelKind.OpenAI;
                    if (((FrameworkElement)setup.FindName("CloudPanel")).Visibility != Visibility.Visible ||
                        ((TextBox)setup.FindName("ModelName")).Text != AssistantModels.DefaultOpenAIModel)
                        throw new InvalidOperationException("The OpenAI wizard must offer a default model and key entry.");
                    var apiKey = (PasswordBox)setup.FindName("ApiKey");
                    apiKey.Password = "openai-test-key";
                    provider.SelectedIndex = (int)ModelKind.Gemini;
                    if (((FrameworkElement)setup.FindName("CloudPanel")).Visibility != Visibility.Visible ||
                        ((TextBox)setup.FindName("ModelName")).Text != AssistantModels.DefaultGeminiModel || apiKey.Password.Length != 0)
                        throw new InvalidOperationException("The Gemini wizard must offer its own default model and key entry.");
                    provider.SelectedIndex = (int)ModelKind.OpenAI;
                    if (apiKey.Password != "openai-test-key")
                        throw new InvalidOperationException("Changing providers must preserve the separate API key drafts.");
                    provider.SelectedIndex = (int)ModelKind.Ollama;
                    var local = (ComboBox)setup.FindName("InstalledModels");
                    if (local.SelectedItem is not LocalModel { Name: "test-model" })
                        throw new InvalidOperationException("The local wizard did not automatically select a suitable model.");
                    setup.UpdateLayout();
                    SaveImage(setup, (int)setup.ActualWidth, (int)setup.ActualHeight, "pet-model-setup-smoke.png");
                    Click(setup, "SaveModelButton");
                    if (store.ReadSetting("model", new ModelOptions(), secret: true) is not { Kind: ModelKind.Ollama, Model: "test-model" })
                        throw new InvalidOperationException("The local wizard did not save the checked model.");
                    setup.Close();
                    Console.WriteLine("PASS WPF separate cloud defaults and automatic Ollama model selection and connection");
                    await CheckFileEditAsync(window, root, store, chatApi);
                    await CheckProjectAsync(window, root, store);
                    await CheckProjectInventoryAsync(window, root, store);
                    await CheckCreationAccessAsync(window, root, store);
                    await CheckCommandReviewAsync(window, root, store);
                    string interruptedId = await PauseProjectAsync(window, root, store);
                    var uncertain = new AssistantJob
                    {
                        Title = "Interrupted side effect",
                        Status = JobStatus.Working,
                        ExternalInProgress = true,
                        EditProject = true,
                        EditablePath = Path.Combine(root, "project"),
                        ProjectCheckpoint = store.LoadJobs().Single(job => job.Id == interruptedId).ProjectCheckpoint
                    };
                    store.Save(uncertain);
                    window.Exit();
                    window = new AssistantWindow(store, runner, models, google, new AssistantVoice(root), hotkeys, pet.DisplayName);
                    window.Present();
                    window.UpdateLayout();
                    var reopenedJobs = (ListBox)window.FindName("Jobs");
                    if (reopenedJobs.Items.OfType<AssistantJob>().Single(job => job.Id == uncertain.Id).Status != JobStatus.Uncertain)
                        throw new InvalidOperationException("An interrupted side effect must require inspection after restart.");
                    reopenedJobs.SelectedItem = reopenedJobs.Items.OfType<AssistantJob>().Single(job => job.Id == interruptedId);
                    Click(window, "ResumeButton");
                    await WaitForProjectAsync(() => store.LoadJobs().Single(job => job.Id == interruptedId).Status == JobStatus.Done);
                    if (File.ReadAllLines(Path.Combine(root, "project", "command-marker")).Single() != "ok" ||
                        store.LoadJobs().Single(job => job.Id == interruptedId).Turns.Last().Text != "Recovered with both clarifications.")
                        throw new InvalidOperationException("Reopening must apply both saved clarifications without rerunning the command.");
                    Console.WriteLine("PASS WPF pause at a command boundary and reopen without rerunning the command");
                    CheckMarkdown();
                    await CheckChatLayoutAsync(window, store);
                    ((ComboBox)window.FindName("CatAccessPicker")).SelectedIndex = 0;
                    await CheckFileTransfersAsync(window, root, store);
                    await CheckFolderTransfersAsync(window, root, store);
                    await CheckLocalTransferAsync(window, root, store);
                    string flexibleId = await CheckFlexibleActionsAsync(window, root, store);
                    window.Exit();
                    var interruptedTransfer = store.LoadJobs().Single(job => job.Id == flexibleId);
                    interruptedTransfer.Transfers.Single().Effects.Single(effect => effect.State == TransferEffectState.Applied)
                        .State = TransferEffectState.Applying;
                    interruptedTransfer.Status = JobStatus.Working;
                    interruptedTransfer.ExternalInProgress = true;
                    store.Save(interruptedTransfer);
                    window = new AssistantWindow(store, runner, models, google, new AssistantVoice(root), hotkeys, pet.DisplayName);
                    window.Present();
                    await CheckReturnAfterRestartAsync(window, root, store, flexibleId);
                    await CheckTransferContextAsync(window, root, store);
                    await CheckQueueAsync(window, root, store, runner);
                    CheckSemanticSearchWindow(window);

                    window.UpdateLayout();
                    SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "assistant-smoke-window.png");
                    CheckCompletionNotifications(window, store, pet);
                    await CheckMinimizedProjectLookupAsync(window, root, store);
                    string planId = await CheckExecutionPlanDraftAsync(window, root, store);
                    window.Exit();
                    window = new AssistantWindow(store, runner, models, google, new AssistantVoice(root), hotkeys, pet.DisplayName);
                    window.Present();
                    await CheckExecutionPlanResumeAsync(window, store, planId);
                    window.Exit();
                    cat.Close();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Console.WriteLine("PASS WPF chat executes a typed timer and leaves dictated text editable");
                    Console.WriteLine("PASS WPF mini-chat shows avatar and next reminder, expand keeps thread and draft");
                    Console.WriteLine("PASS WPF typed cancellation, back, delete-and-keep, and global reminder cancellation");
                }
                catch (Exception error) { failure = error; }
                finally { app.Shutdown(); }
            });
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("WPF integration test failed.", failure);
    }

    private static async Task CheckChatLayoutAsync(AssistantWindow window, AssistantStore store)
    {
        var jobs = (ListBox)window.FindName("Jobs");
        var job = (AssistantJob)jobs.SelectedItem;
        var history = (ColumnDefinition)window.FindName("HistoryColumn");
        var review = (ColumnDefinition)window.FindName("ReviewColumn");
        var transcript = (ScrollViewer)window.FindName("TranscriptScroll");
        var prompt = (TextBox)window.FindName("Prompt");
        window.Width = 1260;
        window.UpdateLayout();
        void NudgeSplitter(string name, Key direction)
        {
            var splitter = (GridSplitter)window.FindName(name);
            splitter.Focus();
            foreach (var routedEvent in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                splitter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(splitter), 0, direction)
                {
                    RoutedEvent = routedEvent
                });
            window.UpdateLayout();
        }

        double initialHistory = history.ActualWidth, initialReview = review.ActualWidth;
        NudgeSplitter("HistoryDivider", Key.Right);
        NudgeSplitter("ReviewDivider", Key.Left);
        double widerHistory = history.ActualWidth, widerReview = review.ActualWidth;
        if (widerHistory <= initialHistory || widerReview <= initialReview ||
            store.ReadSetting("historyWidth", 0.0) != widerHistory ||
            store.ReadSetting("reviewWidth", 0.0) != widerReview)
            throw new InvalidOperationException("Both dividers must resize their panel and save the selected width.");
        window.Width = 860;
        window.UpdateLayout();
        if (((GridSplitter)window.FindName("ReviewDivider")).IsVisible)
            throw new InvalidOperationException("Narrow chat must move the review inline and hide its divider.");
        window.Width = 1260;
        window.UpdateLayout();
        if (history.ActualWidth != widerHistory || review.ActualWidth != widerReview)
            throw new InvalidOperationException("The preferred widths must return when the window is widened.");

        void DragSplitter(string name, double change, bool cancelled = false)
        {
            var splitter = (GridSplitter)window.FindName(name);
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(change, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            double dpi = VisualTreeHelper.GetDpi(splitter).DpiScaleX;
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(change * dpi, 0, cancelled)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            window.UpdateLayout();
        }

        DragSplitter("HistoryDivider", history.MinWidth - widerHistory - 3);
        DragSplitter("ReviewDivider", widerReview - review.MinWidth + 3);
        if (Math.Abs(history.ActualWidth - history.MinWidth) > 1 || Math.Abs(review.ActualWidth - review.MinWidth) > 1)
            throw new InvalidOperationException("Reaching the minimum width must keep both panels open.");
        double restoredHistory = history.ActualWidth, restoredReview = review.ActualWidth;
        DragSplitter("HistoryDivider", -widerHistory, cancelled: true);
        if (history.ActualWidth == 0)
            throw new InvalidOperationException("A cancelled drag must leave the panel open.");

        DragSplitter("HistoryDivider", -widerHistory);
        DragSplitter("ReviewDivider", widerReview);
        window.UpdateLayout();
        if (history.ActualWidth != 0 || review.ActualWidth != 0 ||
            !store.ReadSetting("historyHidden", false) || !store.ReadSetting("reviewHidden", false) ||
            window.FindName("QuickNewButton") is not Button { IsVisible: true } ||
            window.FindName("ReviewPane") is not FrameworkElement { IsVisible: false })
            throw new InvalidOperationException("Both side panels must collapse and leave a new-chat action available.");
        Click(window, "ToggleHistoryButton");
        Click(window, "ToggleReviewButton");
        window.UpdateLayout();
        if (history.ActualWidth != restoredHistory || review.ActualWidth != restoredReview)
            throw new InvalidOperationException("Reopening both panels must restore their widths.");

        double initialPrompt = prompt.ActualHeight;
        prompt.Text = string.Join("\n", Enumerable.Repeat("Draft line", 9));
        window.UpdateLayout();
        if (prompt.VerticalScrollBarVisibility != ScrollBarVisibility.Hidden || prompt.ActualHeight <= initialPrompt)
            throw new InvalidOperationException("The composer must grow without displaying a scrollbar.");
        prompt.Clear();
        int originalTurns = job.Turns.Count;
        for (int index = 0; index < 24; index++)
            job.Turns.Add(new("assistant", $"History line {index}"));
        window.SetPetName("Снежок");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        transcript.ScrollToVerticalOffset(48);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        double offset = transcript.VerticalOffset;
        job.Turns.Add(new("assistant", "Another response while reading history."));
        window.SetPetName("Снежок");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (offset <= 0 || Math.Abs(transcript.VerticalOffset - offset) > 1)
            throw new InvalidOperationException("A new reply must keep the reading position above the bottom.");
        job.Turns.RemoveRange(originalTurns, job.Turns.Count - originalTurns);
        window.SetPetName("Снежок");
        Click(window, "NewButton");
        window.UpdateLayout();
        if (window.FindName("NewChatGraph") is not ChatConstellation { IsVisible: true } graph ||
            graph.ChatCount != jobs.Items.Count || graph.ChatCount == 0)
            throw new InvalidOperationException("The new-chat constellation must include the saved chats.");
        await Task.Delay(900);
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "new-chat-constellation.png");
        jobs.SelectedItem = job;
        Console.WriteLine("PASS WPF constellation, collapsible panels, growing composer and stable transcript scroll");
    }

    private static async Task CheckQueueAsync(AssistantWindow window, string root, AssistantStore store, AssistantRunner runner)
    {
        var access = (ComboBox)window.FindName("CatAccessPicker");
        access.SelectedIndex = 0;
        string source = Directory.CreateDirectory(Path.Combine(root, "queue-source")).FullName;
        string dest = Directory.CreateDirectory(Path.Combine(root, "queue-target")).FullName;
        File.WriteAllText(Path.Combine(source, "report.txt"), "queue");
        var prompt = (TextBox)window.FindName("Prompt");
        var jobs = (ListBox)window.FindName("Jobs");
        var approval = (FrameworkElement)window.FindName("ApprovalPanel");
        Click(window, "NewButton");
        prompt.Text = $"Copy file report.txt from \"{source}\" to \"{dest}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => approval.IsVisible);
        var first = (AssistantJob)jobs.SelectedItem;

        AssistantJob Enqueue(string request)
        {
            Click(window, "NewButton");
            prompt.Text = request;
            Click(window, "SendButton");
            if (jobs.SelectedItem is not AssistantJob { Status: JobStatus.Queued } queued ||
                store.LoadJobs().Single(job => job.Id == queued.Id).Status != JobStatus.Queued)
                throw new InvalidOperationException("The queued task must be visible and saved before execution.");
            return queued;
        }

        var second = Enqueue("напомни через 28 минут первый в очереди");
        var third = Enqueue("напомни через 28 минут второй в очереди");
        var removed = Enqueue("напомни через 28 минут отменённый в очереди");
        Click(window, "CancelQueuedButton");
        if (removed.Status != JobStatus.Cancelled)
            throw new InvalidOperationException("Removing a queued task must cancel it before it runs.");

        var order = new System.Collections.Generic.List<string>();
        void RecordStart(AssistantJob job)
        {
            if (job.Status == JobStatus.Working && (job == second || job == third || job == removed))
                order.Add(job.Id);
        }
        runner.Changed += RecordStart;
        try
        {
            jobs.SelectedItem = first;
            Click(window, "ApproveButton");
            Click(window, "NewButton");
            prompt.Text = "несохранённый черновик";
            await WaitForProjectAsync(() => third.Status == JobStatus.Done);
            if (!order.SequenceEqual(new[] { second.Id, third.Id }) || first.Status != JobStatus.Done ||
                prompt.Text != "несохранённый черновик" || jobs.SelectedItem is not null)
                throw new InvalidOperationException("The queue must run in order without changing the open draft.");
        }
        finally { runner.Changed -= RecordStart; }

        access.SelectedIndex = 1;
        string reviewTarget = Directory.CreateDirectory(Path.Combine(root, "queue-review")).FullName;
        string moveTarget = Directory.CreateDirectory(Path.Combine(root, "queue-move")).FullName;
        Click(window, "NewButton");
        prompt.Text = $"Copy file report.txt from \"{source}\" to \"{reviewTarget}\", ask me first.";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => approval.IsVisible);
        var review = (AssistantJob)jobs.SelectedItem;
        var queuedMove = Enqueue($"Move file report.txt from \"{source}\" to \"{moveTarget}\"");
        jobs.SelectedItem = review;
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => queuedMove.Status == JobStatus.Done);
        if (File.Exists(Path.Combine(source, "report.txt")) ||
            File.ReadAllText(Path.Combine(moveTarget, "report.txt")) != "queue" ||
            queuedMove.Transfers.Single().Effects.Single().State != TransferEffectState.Applied)
            throw new InvalidOperationException("Queued transfers must use the same Extended access policy and journal.");
        Console.WriteLine("PASS WPF queued tasks persist, run in order, can be removed and leave the draft intact");
    }

    private static void CheckSemanticSearchWindow(AssistantWindow window)
    {
        Click(window, "SemanticSearchButton");
        var search = window.OwnedWindows.OfType<SemanticSearchWindow>().Single();
        Click(window, "SemanticSearchButton");
        if (!search.IsVisible || window.OwnedWindows.OfType<SemanticSearchWindow>().Count() != 1 ||
            search.FindName("SearchButton") is not Button { IsEnabled: false })
            throw new InvalidOperationException("The semantic search entry must open one window and require a search folder.");
        search.Close();
        window.Activate();
        Console.WriteLine("PASS WPF semantic search opens from the assistant and requires an explicit folder");
    }

    private static void CheckCompletionNotifications(AssistantWindow window, AssistantStore store, PetSettings pet)
    {
        var previouslyUnread = store.LoadJobs().Where(job => job.UnreadCompletion).Select(job => job.Id).ToHashSet();
        var completions = new System.Collections.Generic.List<AssistantJob>();
        window.JobCompleted += job =>
        {
            completions.Add(job);
            window.ShowUnreadCompletions();
        };
        var prompt = (TextBox)window.FindName("Prompt");
        Click(window, "NewButton");
        prompt.Text = "напомни через 20 минут проверить открытый чат";
        Click(window, "SendButton");
        if (completions.Count != 0 || store.LoadJobs().First().UnreadCompletion)
            throw new InvalidOperationException("An open assistant must not emit a completion notification.");
        window.ShowDueReminders("Напоминание в открытом чате");
        if (((TextBlock)window.FindName("VoiceState")).Text != "Напоминание в открытом чате")
            throw new InvalidOperationException("Reminders due in an open assistant must be visible inside it.");
        Click(window, "NewButton");
        window.Hide();
        prompt.Text = "напомни через 25 минут проверить первый отчёт";
        Click(window, "SendButton");
        if (window.WindowState != WindowState.Minimized || !window.IsVisible || window.TaskbarItemInfo.Overlay is null)
            throw new InvalidOperationException("A background completion must show a badge on the minimized chat window.");

        Click(window, "NewButton");
        window.Hide();
        prompt.Text = "напомни через 30 минут проверить второй отчёт";
        Click(window, "SendButton");
        var newUnread = store.LoadJobs().Where(job => job.UnreadCompletion && !previouslyUnread.Contains(job.Id))
            .Select(job => job.Id).ToHashSet();
        if (completions.Count != 2 || !newUnread.SetEquals(completions.Select(job => job.Id)))
            throw new InvalidOperationException($"Two background completions must be saved as unread. Events: {completions.Count}, unread: {newUnread.Count}.");

        var notice = new FocusNotice(pet, completions[0].Title, () => window.PresentJob(completions[0].Id));
        notice.Show();
        Click(notice, "OpenChatButton");
        notice.Close();
        var jobs = (ListBox)window.FindName("Jobs");
        if (jobs.SelectedItem != completions[0] || window.WindowState == WindowState.Minimized ||
            store.LoadJobs().Single(job => job.Id == completions[0].Id).UnreadCompletion ||
            window.TaskbarItemInfo.Overlay is null)
            throw new InvalidOperationException("Clicking a notification must read only its own chat.");

        jobs.SelectedItem = completions[1];
        var remaining = store.LoadJobs().Where(job => job.UnreadCompletion).Select(job => job.Id).ToHashSet();
        if (!remaining.SetEquals(previouslyUnread) || (window.TaskbarItemInfo.Overlay is null) != (remaining.Count == 0))
            throw new InvalidOperationException("Reading both chats must remove their unread badges.");
        Console.WriteLine("PASS WPF task completion badge and notification open the matching chat");
    }

    private static async Task CheckFileTransfersAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string source = Path.Combine(root, "transfer-source");
        string copy = Path.Combine(root, "transfer-copy");
        string moved = Path.Combine(root, "transfer-move");
        foreach (string folder in new[] { source, copy, moved })
            Directory.CreateDirectory(folder);
        string original = Path.Combine(source, "report.txt");
        string copiedFile = Path.Combine(copy, "report.txt");
        string movedFile = Path.Combine(moved, "report.txt");
        File.WriteAllText(original, "report content");

        var prompt = (TextBox)window.FindName("Prompt");
        var approval = (TextBox)window.FindName("ApprovalText");
        var panel = (FrameworkElement)window.FindName("ApprovalPanel");
        var send = (Button)window.FindName("SendButton");
        Click(window, "NewButton");
        prompt.Text = $"Copy file report.txt from \"{source}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (store.LoadJobs().First().Status != JobStatus.Waiting || !File.Exists(original))
            throw new InvalidOperationException("A transfer without a destination must ask for it.");
        prompt.Text = $"To \"{copy}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        if (!approval.Text.Contains(original) || !approval.Text.Contains(copiedFile) || File.Exists(copiedFile))
            throw new InvalidOperationException("The transfer preview must show both paths before copying.");
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (!File.Exists(original) || File.ReadAllText(copiedFile) != "report content")
            throw new InvalidOperationException("Copying must retain the original.");

        Click(window, "NewButton");
        prompt.Text = $"Move file report.txt from \"{source}\" to \"{moved}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        File.WriteAllText(movedFile, "existing");
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (store.LoadJobs().First().Status != JobStatus.Failed || !File.Exists(original) ||
            File.ReadAllText(movedFile) != "existing")
            throw new InvalidOperationException("A destination created after approval was requested must be preserved.");
        File.Delete(movedFile);

        Click(window, "NewButton");
        prompt.Text = $"Move file report.txt from \"{source}\" to \"{moved}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (File.Exists(original) || File.ReadAllText(movedFile) != "report content")
            throw new InvalidOperationException("Moving must transfer the original to the destination.");
        window.UpdateLayout();
        var transcript = (ItemsControl)window.FindName("Transcript");
        var resultLine = transcript.Items.OfType<AssistantWindow.ChatLine>()
            .Single(line => line.TransferPaths?.Contains(movedFile) == true);
        if (transcript.ItemContainerGenerator.ContainerFromItem(resultLine) is not ContentPresenter resultPresenter ||
            transcript.ItemTemplate.FindName("AssistantText", resultPresenter) is not ChatMarkdown resultMarkdown ||
            ResultLinks(resultMarkdown).SingleOrDefault() is not { ToolTip: TextBlock movedTip } movedLink ||
            movedTip.Text != movedFile || new TextRange(movedLink.ContentStart, movedLink.ContentEnd).Text != "report.txt")
            throw new InvalidOperationException("The transfer result must bind a short filename link with the full destination path.");
        Console.WriteLine("PASS WPF cross-folder copy and move, clarification, preview and collision protection");

        string batchSource = Path.Combine(root, "batch-source");
        string batchCopy = Path.Combine(root, "batch-copy");
        string batchMove = Path.Combine(root, "batch-move");
        foreach (string folder in new[] { batchSource, batchCopy, batchMove })
            Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(batchSource, "report.txt"), "report");
        File.WriteAllText(Path.Combine(batchSource, "notes.csv"), "notes");
        Directory.CreateDirectory(Path.Combine(batchSource, "nested"));
        File.WriteAllText(Path.Combine(batchSource, "nested", "untouched.txt"), "nested");

        string request = $"Copy files report.txt and notes.csv from \"{batchSource}\" to \"{batchCopy}\"";
        Click(window, "NewButton");
        prompt.Text = request;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        string targetReport = Path.Combine(batchCopy, "report.txt");
        string targetNotes = Path.Combine(batchCopy, "notes.csv");
        if (!approval.Text.Contains(targetReport) || !approval.Text.Contains(targetNotes) || Directory.GetFiles(batchCopy).Length != 0)
            throw new InvalidOperationException("A batch preview must list both files without copying either.");
        File.WriteAllText(targetNotes, "already here");
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (File.Exists(targetReport) || File.ReadAllText(targetNotes) != "already here")
            throw new InvalidOperationException("A conflict in a later file must block the whole batch before writing.");
        File.Delete(targetNotes);

        Click(window, "NewButton");
        prompt.Text = request;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        using (File.Open(Path.Combine(batchSource, "notes.csv"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, "ApproveButton");
            await WaitForProjectAsync(() => send.IsEnabled);
        }
        var partial = store.LoadJobs().First();
        if (partial.Status != JobStatus.Failed || !partial.Turns.Last().Text.Contains(targetReport) ||
            File.ReadAllText(targetReport) != "report" || File.Exists(targetNotes))
            throw new InvalidOperationException("An error during execution must report the files already transferred.");
        File.Delete(targetReport);

        Click(window, "NewButton");
        prompt.Text = request;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (File.ReadAllText(targetReport) != "report" || File.ReadAllText(targetNotes) != "notes" ||
            Directory.GetFiles(batchSource).Length != 2)
            throw new InvalidOperationException("Batch copy must keep both originals.");

        Click(window, "NewButton");
        prompt.Text = $"Перенести все файлы из \"{batchSource}\" в \"{batchMove}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        if (approval.Text.Contains("untouched.txt"))
            throw new InvalidOperationException("The all-files preview must exclude nested files.");
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (Directory.GetFiles(batchSource).Length != 0 || Directory.GetFiles(batchMove).Length != 2 ||
            !File.Exists(Path.Combine(batchSource, "nested", "untouched.txt")))
            throw new InvalidOperationException("Batch move must move only the files in the approved preview.");
        Console.WriteLine("PASS WPF batch copy and move, full preview, preflight and top-level selection");
    }

    private static async Task CheckLocalTransferAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "local-downloads")).FullName;
        var docs = Directory.CreateDirectory(Path.Combine(root, "local-project", "docs"));
        const string name = "Задание на практику - Тестирование ПО (2026) (1)";
        File.WriteAllText(Path.Combine(source, name + ".pdf"), "pdf fixture");
        File.WriteAllText(Path.Combine(source, name + ".txt"), "text fixture");
        var options = store.ReadSetting("model", new ModelOptions(), secret: true);
        store.WriteSetting("model", new ModelOptions(), secret: true);
        try
        {
            Click(window, "NewButton");
            var prompt = (TextBox)window.FindName("Prompt");
            var panel = (FrameworkElement)window.FindName("ApprovalPanel");
            var job = (ListBox)window.FindName("Jobs");
            string original = $"братан возьми файл из \"{source}\" {name} и перенеси его в наш проект в папку с документами";
            prompt.Text = "поставь таймер на 12 минут";
            Click(window, "SendButton");
            await WaitForProjectAsync(() => job.SelectedItem is AssistantJob { Status: JobStatus.Done });
            window.SetEditableFile(docs.Parent!.FullName, project: true);
            var interrupted = (AssistantJob)job.SelectedItem;
            interrupted.Status = JobStatus.Failed;
            interrupted.ProjectCheckpoint = new() { Root = docs.Parent.FullName, Request = original, Turns = [] };
            window.RefreshPauseState();
            if (window.FindName("ResumeLabel") is not TextBlock { IsVisible: true, Text.Length: > 0 })
                throw new InvalidOperationException("The resume action must have a visible label.");
            Click(window, "ResumeButton");
            var send = (Button)window.FindName("SendButton");
            await WaitForProjectAsync(() => interrupted.Status == JobStatus.Waiting && send.IsEnabled);
            if (interrupted.ProjectCheckpoint is not null || !interrupted.Turns.Last().Text.Contains(name + ".pdf") ||
                !interrupted.Turns.Last().Text.Contains(name + ".txt") || panel.IsVisible)
                throw new InvalidOperationException("Resuming a legacy transfer must offer matching local files without invoking the model.");

            prompt.Text = "давай тхт";
            Click(window, "SendButton");
            await WaitForProjectAsync(() => panel.IsVisible || interrupted.Status is JobStatus.Failed or JobStatus.Approval ||
                interrupted.Status == JobStatus.Waiting && interrupted.Turns.Any(turn => turn is { Role: "user", Text: "давай тхт" }));
            if (!panel.IsVisible)
                throw new InvalidOperationException($"Selecting TXT did not reach approval: {interrupted.Status}: {interrupted.Turns.Last().Text}");
            if (File.Exists(Path.Combine(docs.FullName, name + ".txt")))
                throw new InvalidOperationException("The selected file must wait for transfer approval.");
            Click(window, "ApproveButton");
            await WaitForProjectAsync(() => interrupted.Status == JobStatus.Done);
            if (File.Exists(Path.Combine(source, name + ".txt")) || !File.Exists(Path.Combine(source, name + ".pdf")) ||
                File.ReadAllText(Path.Combine(docs.FullName, name + ".txt")) != "text fixture")
                throw new InvalidOperationException("Only the chosen TXT must move into the project docs.");

            Click(window, "NewButton");
            window.SetEditableFile(docs.Parent.FullName, project: true);
            prompt.Text = original;
            Click(window, "SendButton");
            await WaitForProjectAsync(() => panel.IsVisible);
            Click(window, "DeclineButton");
            await WaitForProjectAsync(() => !panel.IsVisible && send.IsEnabled);
            if (!File.Exists(Path.Combine(source, name + ".pdf")))
                throw new InvalidOperationException("A fresh request must take the same local route and honor rejection.");

            File.WriteAllText(Path.Combine(source, name + ".txt"), "text fixture");
            prompt.Text = original;
            Click(window, "SendButton");
            await WaitForProjectAsync(() => job.SelectedItem is AssistantJob { Status: JobStatus.Waiting } && send.IsEnabled);
            prompt.Text = "а давай ты соберешь эти два файла в папку и перенесешь саму папку";
            Click(window, "SendButton");
            await WaitForProjectAsync(() => panel.IsVisible);
            string grouped = Path.Combine(docs.FullName, name);
            if (Directory.Exists(grouped) || !((TextBox)window.FindName("ApprovalText")).Text.Contains(grouped))
                throw new InvalidOperationException("The new folder must appear in the approval preview before it exists.");
            Click(window, "ApproveButton");
            await WaitForProjectAsync(() => job.SelectedItem is AssistantJob { Status: JobStatus.Done } && send.IsEnabled);
            if (!File.Exists(Path.Combine(grouped, name + ".txt")) || !File.Exists(Path.Combine(grouped, name + ".pdf")) ||
                Directory.GetFiles(source).Length != 0)
                throw new InvalidOperationException("Both files must move into the approved folder.");
        }
        finally { store.WriteSetting("model", options, secret: true); }
        Console.WriteLine("PASS WPF transfer understands colloquial TXT and grouping both files, with approval");
    }

    private static async Task<string> CheckFlexibleActionsAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "action-source")).FullName;
        string project = Directory.CreateDirectory(Path.Combine(root, "action-project")).FullName;
        string grouped = Path.Combine(project, "docs", "Для сдачи");
        string txt = Path.Combine(source, "Схема сети.txt");
        string pdf = Path.Combine(source, "Схема сети.pdf");
        File.WriteAllText(txt, "text");
        File.WriteAllText(pdf, "pdf");
        File.WriteAllText(Path.Combine(source, "Посторонний файл.txt"), "keep");
        store.WriteSetting("model", new ModelOptions(ModelKind.Gemini, "test-model", "test-key"), secret: true);
        ((ComboBox)window.FindName("CatAccessPicker")).SelectedIndex = 1;
        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        var prompt = (TextBox)window.FindName("Prompt");
        var send = (Button)window.FindName("SendButton");
        var approval = (FrameworkElement)window.FindName("ApprovalPanel");
        var list = (ListBox)window.FindName("Jobs");
        async Task<AssistantJob> Send(string request)
        {
            prompt.Text = request;
            Click(window, "SendButton");
            await WaitForProjectAsync(() => send.IsEnabled || approval.IsVisible);
            return (AssistantJob)list.SelectedItem;
        }

        var task = await Send($"Из \"{source}\" захвати задание про сеть и положи в проект");
        if (task.Status != JobStatus.Waiting || task.TransferSearch?.Candidates.Length != 2 ||
            task.ProjectCheckpoint is not null || Directory.Exists(grouped) || approval.IsVisible)
            throw new InvalidOperationException("The model must route a free-form task to file search and ask about genuine ambiguity.");

        await Send("Забери обе версии в свежий каталог «Для сдачи» под документацией проекта");
        if (task.Status != JobStatus.Done || approval.IsVisible || File.Exists(pdf) || File.Exists(txt) ||
            task.Transfers.Single().Effects.Length != 2 ||
            !task.Transfers.Single().Effects.All(effect => effect.State == TransferEffectState.Applied) ||
            File.ReadAllText(Path.Combine(grouped, "Схема сети.pdf")) != "pdf" ||
            File.ReadAllText(Path.Combine(grouped, "Схема сети.txt")) != "text")
            throw new InvalidOperationException("A clarification must update the plan and run without approval in Extended access.");

        await Send("Текстовую верни, PDF пусть остаётся");
        if (task.Status != JobStatus.Done || approval.IsVisible || File.ReadAllText(txt) != "text" || File.Exists(pdf) ||
            File.Exists(Path.Combine(grouped, "Схема сети.txt")) || !File.Exists(Path.Combine(grouped, "Схема сети.pdf")))
            throw new InvalidOperationException("A semantic follow-up must return only the selected journaled file.");

        string reviewSource = Directory.CreateDirectory(Path.Combine(root, "action-review-source")).FullName;
        string reviewTarget = Directory.CreateDirectory(Path.Combine(root, "action-review-target")).FullName;
        File.WriteAllText(Path.Combine(reviewSource, "report.txt"), "review");
        Click(window, "NewButton");
        var review = await Send($"Move file report.txt from \"{reviewSource}\" to \"{reviewTarget}\", ask me first.");
        if (review.Status != JobStatus.Approval || !approval.IsVisible || File.Exists(Path.Combine(reviewTarget, "report.txt")))
            throw new InvalidOperationException("Extended access must respect an explicit request for review.");
        Click(window, "DeclineButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        Console.WriteLine("PASS WPF free-form file search, revised group transfer and selective return through model tools");
        return task.Id;
    }

    private static async Task CheckReturnAfterRestartAsync(AssistantWindow window, string root, AssistantStore store, string id)
    {
        var model = store.ReadSetting("model", new ModelOptions(), secret: true);
        store.WriteSetting("model", new ModelOptions(), secret: true);
        try
        {
            var list = (ListBox)window.FindName("Jobs");
            var prompt = (TextBox)window.FindName("Prompt");
            var send = (Button)window.FindName("SendButton");
            var approval = (FrameworkElement)window.FindName("ApprovalPanel");
            var task = list.Items.OfType<AssistantJob>().Single(job => job.Id == id);
            var other = list.Items.OfType<AssistantJob>().First(job => job.Id != id &&
                job.Transfers.Any(receipt => receipt.Move && receipt.Effects.Any(effect => effect.State == TransferEffectState.Applied)));
            list.SelectedItem = task;
            var pdf = task.Transfers.Single().Effects.Single(effect => effect.Destination.EndsWith(".pdf", StringComparison.Ordinal));
            if (task.Status != JobStatus.Stopped || pdf.State != TransferEffectState.Applied)
                throw new InvalidOperationException("Startup must reconcile a move interrupted after the filesystem write.");
            async Task Send(string request)
            {
                prompt.Text = request;
                Click(window, "SendButton");
                await WaitForProjectAsync(() => send.IsEnabled || approval.IsVisible);
                if (approval.IsVisible)
                    throw new InvalidOperationException("Extended access must not request routine approval.");
            }

            File.WriteAllText(pdf.Source, "do not replace");
            await Send("верни обратно");
            if (task.Status != JobStatus.Failed || File.ReadAllText(pdf.Source) != "do not replace" || !File.Exists(pdf.Destination))
                throw new InvalidOperationException("An occupied original path must block undo without moving either file.");
            File.Delete(pdf.Source);
            string[] otherPaths = other.Transfers.SelectMany(receipt => receipt.Effects)
                .Where(effect => effect.State == TransferEffectState.Applied).Select(effect => effect.Destination).ToArray();
            await Send("верни обратно");
            await Send("верни обратно");
            if (task.Status != JobStatus.Done || File.ReadAllText(pdf.Source) != "pdf" || File.Exists(pdf.Destination) ||
                !otherPaths.All(File.Exists) || !task.Turns.Last().Text.Contains("already", StringComparison.OrdinalIgnoreCase) &&
                !task.Turns.Last().Text.Contains("уже", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Offline undo after restarting must be idempotent and scoped to the current chat.");
            await Send($"верни обратно из чата «{other.Title}»");
            if (task.Status != JobStatus.Done || otherPaths.Any(File.Exists))
                throw new InvalidOperationException("An exact cross-chat reference must allow returning that chat's files.");
            Click(window, "NewButton");
            window.SetEditableFile(Path.Combine(root, "action-project"), project: true);
            await Send("верни обратно");
            if (list.SelectedItem is not AssistantJob { Status: JobStatus.Waiting } fresh || fresh.Steps.Count != 0)
                throw new InvalidOperationException("A chat without recorded effects must ask instead of running project commands.");
            Console.WriteLine("PASS WPF persisted undo after restart with no model, collision protection and chat isolation");
        }
        finally { store.WriteSetting("model", model, secret: true); }
    }

    private static async Task CheckTransferContextAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "related-source")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(root, "related-project", "docs")).FullName;
        foreach (string name in new[] { "report.pdf", "report.txt", "test-other.txt", "test-another.txt" })
            File.WriteAllText(Path.Combine(source, name), name);
        ((ComboBox)window.FindName("CatAccessPicker")).SelectedIndex = 1;
        Click(window, "NewButton");
        window.SetEditableFile(Path.GetDirectoryName(destination), project: true);
        var jobs = (ListBox)window.FindName("Jobs");
        var prompt = (TextBox)window.FindName("Prompt");
        var send = (Button)window.FindName("SendButton");
        async Task<AssistantJob> Send(string request)
        {
            prompt.Text = request;
            Click(window, "SendButton");
            await WaitForProjectAsync(() => send.IsEnabled);
            return (AssistantJob)jobs.SelectedItem;
        }

        var job = await Send($"Move file report.pdf from \"{source}\" to \"{destination}\"");
        await Send("там ещё тхт есть");
        if (job.Status != JobStatus.Done || job.Transfers.Count != 1 ||
            job.Turns.Last().TransferPaths is not [var txtPath] || txtPath != Path.Combine(source, "report.txt") ||
            File.Exists(Path.Combine(destination, "report.txt")))
            throw new InvalidOperationException("A format mention should verify the existing TXT without moving it.");
        await Send("а теперь ещё и тхт");
        if (job.Status != JobStatus.Done || Directory.GetFiles(destination).Length != 2 ||
            !File.Exists(Path.Combine(destination, "report.txt")) || !File.Exists(Path.Combine(source, "test-other.txt")))
            throw new InvalidOperationException("The follow-up must retain the previous route and select only the same file's TXT version.");
        await Send("Что и куда ты переносил?");
        if (!job.Turns.Last().Text.Contains(Path.Combine(source, "report.pdf")) ||
            !job.Turns.Last().Text.Contains(Path.Combine(destination, "report.txt")))
            throw new InvalidOperationException("The chat must report completed transfers from its journal.");
        await Send("отмена, назад верни");
        if (!File.Exists(Path.Combine(source, "report.txt")) || File.Exists(Path.Combine(destination, "report.txt")) ||
            !File.Exists(Path.Combine(destination, "report.pdf")))
            throw new InvalidOperationException("A short undo must revert only the last transfer.");
        await Send("а теперь скопируй тхт");
        if (!File.Exists(Path.Combine(source, "report.txt")) || !File.Exists(Path.Combine(destination, "report.txt")))
            throw new InvalidOperationException("A follow-up can explicitly change a move into a copy of the same subject.");

        Click(window, "NewButton");
        job = await Send($"Перенеси файл, текстовый вариант отчёта, из \"{source}\" в \"{destination}\"");
        if (job.Status != JobStatus.Waiting || job.Transfers.Count != 0 ||
            Directory.GetFiles(source, "test-*.txt").Length != 2)
            throw new InvalidOperationException("A model's broad selection cannot authorize a mass transfer.");

        string groupSource = Directory.CreateDirectory(Path.Combine(root, "group-context-source")).FullName;
        string groupProject = Directory.CreateDirectory(Path.Combine(root, "group-context-project")).FullName;
        string groupDocs = Directory.CreateDirectory(Path.Combine(groupProject, "docs")).FullName;
        File.WriteAllText(Path.Combine(groupSource, "report.pdf"), "pdf");
        File.WriteAllText(Path.Combine(groupSource, "report.txt"), "txt");
        File.WriteAllText(Path.Combine(groupDocs, "unrelated.txt"), "keep");
        Click(window, "NewButton");
        window.SetEditableFile(groupProject, project: true);
        job = await Send($"Перенеси файл report из \"{groupSource}\" в \"{groupDocs}\"");
        if (job.Status != JobStatus.Waiting || job.Transfers.Count != 0 ||
            !job.Turns.Last().Text.Contains("report.pdf") || !job.Turns.Last().Text.Contains("report.txt"))
            throw new InvalidOperationException("A provider cannot choose PDF when the user gave an extensionless name with two formats.");
        await Send("тхт");
        if (!File.Exists(Path.Combine(groupDocs, "report.txt")) || File.Exists(Path.Combine(groupDocs, "report.pdf")))
            throw new InvalidOperationException("The user's format clarification must select only TXT.");
        await Send("и пдф");
        await Send("Отлично, теперь создай папку, положи эти два файла туда и перенеси обратно в исходную папку");
        string group = Path.Combine(groupSource, "report");
        if (job.Status != JobStatus.Done || job.Transfers.Last().Effects.Length != 2 ||
            job.Turns.Last().TransferPaths?.FirstOrDefault() != group ||
            File.ReadAllText(Path.Combine(group, "report.pdf")) != "pdf" ||
            File.ReadAllText(Path.Combine(group, "report.txt")) != "txt" ||
            Directory.GetFiles(groupDocs).Single() != Path.Combine(groupDocs, "unrelated.txt"))
            throw new InvalidOperationException("A compound follow-up must group only the actual recent files at their original location.");
        var groupedView = new ChatMarkdown { Markdown = job.Turns.Last().Text, TransferPaths = job.Turns.Last().TransferPaths };
        var linkedBlocks = groupedView.Document.Blocks.OfType<Paragraph>()
            .Where(block => block.Inlines.OfType<Hyperlink>().Any()).ToArray();
        if (linkedBlocks.Length != 3 || linkedBlocks[0].Margin.Left >= linkedBlocks[1].Margin.Left ||
            linkedBlocks[2].Margin.Left != linkedBlocks[1].Margin.Left)
            throw new InvalidOperationException("The result must render files nested under the created folder.");
        await Send($"теперь верни всё как было, положи два файла прямо в \"{groupSource}\"");
        if (job.Status != JobStatus.Done || Directory.Exists(group) ||
            File.ReadAllText(Path.Combine(groupSource, "report.pdf")) != "pdf" ||
            File.ReadAllText(Path.Combine(groupSource, "report.txt")) != "txt" ||
            Directory.GetFiles(groupDocs).Single() != Path.Combine(groupDocs, "unrelated.txt"))
            throw new InvalidOperationException("Restoring the original layout must skip the intermediate project folder and remove the empty group.");
        await Send("и пдф");
        if (job.Status != JobStatus.Done || !File.Exists(Path.Combine(groupSource, "report.pdf")))
            throw new InvalidOperationException("A repeated format request must recognize the file already at its intended destination.");

        string observedSource = Directory.CreateDirectory(Path.Combine(root, "observed-source")).FullName;
        string observedProject = Directory.CreateDirectory(Path.Combine(root, "observed-project")).FullName;
        string observedDocs = Directory.CreateDirectory(Path.Combine(observedProject, "docs")).FullName;
        File.WriteAllText(Path.Combine(observedSource, "report.txt"), "new text");
        File.WriteAllText(Path.Combine(observedDocs, "report.pdf"), "existing PDF");
        File.WriteAllText(Path.Combine(observedDocs, "unrelated.txt"), "keep");
        Click(window, "NewButton");
        window.SetEditableFile(observedProject, project: true);
        job = await Send($"Move file report.txt from \"{observedSource}\" to \"{observedDocs}\"");
        await Send("и пдф");
        if (job.Transfers.Count != 1 || job.ObservedTransferFiles?.Files.Any(item =>
                item.Current == Path.Combine(observedDocs, "report.pdf") && item.Original is null) != true)
            throw new InvalidOperationException("The already present PDF must be observed without recording it as a transfer.");
        await Send($"Создай папку для этих двух файлов, тхт и пдф, и перенеси в \"{observedSource}\"");
        string observedGroup = Path.Combine(observedSource, "report");
        if (job.Status != JobStatus.Done || job.Transfers.Count != 2 || job.Transfers.Last().Effects.Length != 2 ||
            File.ReadAllText(Path.Combine(observedGroup, "report.pdf")) != "existing PDF" ||
            File.ReadAllText(Path.Combine(observedGroup, "report.txt")) != "new text" ||
            Directory.GetFiles(observedDocs).Single() != Path.Combine(observedDocs, "unrelated.txt") ||
            File.Exists(Path.Combine(observedSource, "report.txt")))
            throw new InvalidOperationException($"The app must reject the one-file plan and group both the moved TXT and observed PDF. " +
                $"Actual result: {job.Status}, {job.Transfers.Count} transfers. {job.Turns.Last().Text}");
        Console.WriteLine("PASS WPF transfer follow-up keeps the file subject and route, blocks broad selection and supports undo");
    }

    private static async Task CheckFolderTransfersAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string source = Path.Combine(root, "Archive");
        string copy = Path.Combine(root, "folder-copy");
        string move = Path.Combine(root, "folder-move");
        Directory.CreateDirectory(Path.Combine(source, "nested", "empty"));
        Directory.CreateDirectory(copy);
        Directory.CreateDirectory(move);
        File.WriteAllText(Path.Combine(source, "nested", "data.txt"), "nested content");
        string copied = Path.Combine(copy, "Archive");
        string moved = Path.Combine(move, "Archive");

        var prompt = (TextBox)window.FindName("Prompt");
        var panel = (FrameworkElement)window.FindName("ApprovalPanel");
        var approval = (TextBox)window.FindName("ApprovalText");
        var send = (Button)window.FindName("SendButton");
        string copyRequest = $"Скопируй папку \"{source}\" в \"{copy}\"";
        ClickThemeMenu(window);

        Click(window, "NewButton");
        prompt.Text = copyRequest;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        if (!approval.Text.Contains(source) || !approval.Text.Contains(copied) || Directory.Exists(copied))
            throw new InvalidOperationException("A whole folder must appear in the preview without being copied.");
        window.Width = 1260;
        window.UpdateLayout();
        if (window.FindName("TransferDetailsPane") is not FrameworkElement { IsVisible: true } ||
            window.FindName("TransferRoute") is not FrameworkElement { IsVisible: true } ||
            ((ItemsControl)window.FindName("TransferEntries")).Items.OfType<TransferDetailRow>()
                .SingleOrDefault(row => row.Name == "empty") is not { IsFolder: true, IsEmpty: true, Depth: 2 })
            throw new InvalidOperationException("Wide chat must display the verified folder tree and transfer paths.");
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "assistant-transfer-redesign.png");
        File.WriteAllText(Path.Combine(source, "nested", "added.txt"), "added after preview");
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (store.LoadJobs().First().Status != JobStatus.Failed || Directory.Exists(copied))
            throw new InvalidOperationException("A change inside the folder must invalidate its preview before copying.");

        Click(window, "NewButton");
        prompt.Text = $"Скопируй папку \"{source}\" в \"{Path.Combine(source, "nested")}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => send.IsEnabled || panel.IsVisible);
        if (panel.IsVisible || store.LoadJobs().First().Status != JobStatus.Failed)
            throw new InvalidOperationException("A folder cannot be copied into its own subtree.");

        Click(window, "NewButton");
        prompt.Text = copyRequest;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        using (File.Open(Path.Combine(source, "nested", "data.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, "ApproveButton");
            await WaitForProjectAsync(() => send.IsEnabled);
        }
        if (store.LoadJobs().First().Status != JobStatus.Failed || Directory.EnumerateFileSystemEntries(copy).Any())
            throw new InvalidOperationException("A failed folder copy must leave neither a partial copy nor a staging directory.");

        Click(window, "NewButton");
        prompt.Text = copyRequest;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (File.ReadAllText(Path.Combine(copied, "nested", "data.txt")) != "nested content" ||
            !Directory.Exists(Path.Combine(copied, "nested", "empty")) || !Directory.Exists(source))
            throw new InvalidOperationException("Folder copy must preserve the whole tree and the source.");

        Click(window, "NewButton");
        prompt.Text = $"Перенеси папку \"{source}\" в \"{move}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        Directory.CreateDirectory(moved);
        File.WriteAllText(Path.Combine(moved, "existing.txt"), "keep");
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (store.LoadJobs().First().Status != JobStatus.Failed || !Directory.Exists(source) ||
            File.ReadAllText(Path.Combine(moved, "existing.txt")) != "keep")
            throw new InvalidOperationException("Moving a folder must preserve an existing destination.");
        File.Delete(Path.Combine(moved, "existing.txt"));
        Directory.Delete(moved);

        Click(window, "NewButton");
        prompt.Text = $"Перенеси папку \"{source}\" в \"{move}\"";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => panel.IsVisible);
        Click(window, "ApproveButton");
        await WaitForProjectAsync(() => send.IsEnabled);
        if (Directory.Exists(source) || File.ReadAllText(Path.Combine(moved, "nested", "added.txt")) != "added after preview" ||
            !Directory.Exists(Path.Combine(moved, "nested", "empty")))
            throw new InvalidOperationException("Folder move must preserve the whole tree in the destination.");
        ClickThemeMenu(window);
        Console.WriteLine("PASS WPF whole-folder copy and move, nested and empty directories, stale previews and collisions");
    }

    private static async Task CheckFileEditAsync(AssistantWindow window, string root, AssistantStore store, FakeApi api)
    {
        string path = Path.Combine(root, "this-is-a-long-file-name-for-edit-preview.md");
        File.WriteAllText(path, "hello\n");
        store.WriteSetting("model", new ModelOptions(ModelKind.Gemini, "test-model", "test-key"), secret: true);
        Click(window, "NewButton");
        window.SetEditableFile(path);
        string reference = Path.Combine(root, "reference.md");
        File.WriteAllText(reference, "reference-only-marker");
        window.AddFiles([reference]);
        var picker = (Button)window.FindName("EditFileButton");
        if (picker.ToolTip as string != path || picker.Content is not string label ||
            !label.Contains('…') || !label.EndsWith(".md", StringComparison.Ordinal))
            throw new InvalidOperationException("The selected file button must shorten the name and show the full path on hover.");
        if (!((Button)window.FindName("AttachButton")).IsVisible ||
            !((TextBlock)window.FindName("AttachmentNames")).Text.Contains("reference.md"))
            throw new InvalidOperationException("Reference attachments must remain visible alongside the selected file.");

        var autoApply = (CheckBox)window.FindName("AutoApplyFileEdits");
        var createBackup = (CheckBox)window.FindName("CreateFileBackup");
        if (autoApply.IsChecked != true || createBackup.IsChecked != true)
            throw new InvalidOperationException("Automatic edits and backups must be on for a newly selected file.");
        foreach (var (request, before, proposal, apply, automatic, backupEnabled) in new[]
        {
            ("Add world.", "hello\n", "hello world\n", false, false, true),
            ("Add world.", "hello\n", "hello world\n", true, false, true),
            ("Fix the remaining failing tests.", "hello world\n", "hello again\n", true, false, true),
            ("Apply another edit.", "hello again\n", "hello automatically\n", true, true, true),
            ("Apply without a backup.", "hello automatically\n", "hello without backup\n", true, true, false)
        })
        {
            autoApply.IsChecked = automatic;
            createBackup.IsChecked = backupEnabled;
            autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            var prompt = (TextBox)window.FindName("Prompt");
            prompt.Text = request;
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(prompt), 0, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            prompt.RaiseEvent(enter);
            if (!enter.Handled || prompt.Text.Length != 0)
                throw new InvalidOperationException("Enter must submit the chat message.");
            var send = (Button)window.FindName("SendButton");
            for (int attempt = 0; !send.IsEnabled && attempt < 100; attempt++)
                await Task.Delay(20);
            if (!automatic)
            {
                if (!((FrameworkElement)window.FindName("FilePreviewPanel")).IsVisible ||
                    File.ReadAllText(path) != before ||
                    !((DiffPreview)window.FindName("FilePreviewDiff")).Text.Contains("+ " + proposal.TrimEnd('\n')))
                    throw new InvalidOperationException("The chat must show the specific Gemini edit without writing it. " +
                        store.LoadJobs().First().Turns.Last().Text);
                Click(window, apply ? "ApplyFileButton" : "DeclineFileButton");
            }
            else if (((FrameworkElement)window.FindName("FilePreviewPanel")).IsVisible)
                throw new InvalidOperationException("Auto-apply must save without showing the manual confirmation.");
            string expected = apply ? proposal : before;
            if (File.ReadAllText(path) != expected)
                throw new InvalidOperationException("Discard must leave the file alone and Apply must write the reviewed content.");
            if (apply)
            {
                var saved = store.LoadJobs().First();
                var edit = saved.Turns.Last().FileEdit;
                if (edit?.Diff is not { } savedDiff || edit.Path != path || !savedDiff.Contains("+ " + proposal.TrimEnd('\n')) ||
                    (backupEnabled ? !File.Exists(edit.BackupPath) || Path.GetDirectoryName(edit.BackupPath) != Path.Combine(root, "temp")
                        : edit.BackupPath is not null) || saved.Steps.Count != 0)
                    throw new InvalidOperationException("An applied diff and any enabled backup must remain in the chat without adding a log message.");
                var transcript = (ItemsControl)window.FindName("Transcript");
                var entry = transcript.Items.OfType<AssistantWindow.ChatLine>().Last();
                window.UpdateLayout();
                if (transcript.ItemContainerGenerator.ContainerFromItem(entry) is not ContentPresenter presenter ||
                    transcript.ItemTemplate.FindName("AppliedEdit", presenter) is not Expander card ||
                    !card.IsVisible || card.IsExpanded)
                    throw new InvalidOperationException("The saved edit must be shown as a collapsed card.");
                card.IsExpanded = true;
                window.UpdateLayout();
                if (transcript.ItemTemplate.FindName("AppliedDiff", presenter) is not DiffPreview shown ||
                    !shown.IsVisible || shown.Text != savedDiff)
                    throw new InvalidOperationException("The expanded card must show the exact applied edit saved to chat history.");
            }
        }
        if (store.LoadJobs().First().EditablePath != path || picker.ToolTip as string != path)
            throw new InvalidOperationException("The selected file must remain attached to its chat across messages.");
        var legacy = (AssistantJob)((ListBox)window.FindName("Jobs")).SelectedItem;
        const string backup = "old-edit.bak";
        legacy.Turns.Add(new("assistant", "Правка сохранена в исходном файле."));
        legacy.Turns.Add(new("user", "Следующая просьба"));
        legacy.Steps.Add("Резервная копия — " + backup);
        Click(window, "ClearEditFileButton");
        if (store.LoadJobs().First().EditablePath is not null || picker.ToolTip is not null)
            throw new InvalidOperationException("Clearing the selected file must detach it from the chat.");
        if (api.Requests != 5 || Directory.GetFiles(root, "TapTapCat-*.bak").Length != 0 ||
            Directory.GetFiles(Path.Combine(root, "temp"), "TapTapCat-*.bak").Length != 3 ||
            autoApply.IsChecked != true || createBackup.IsChecked != true)
            throw new InvalidOperationException("Backups belong in temp and file preferences must reset after clearing the file.");
        var lines = ((ItemsControl)window.FindName("Transcript")).Items.OfType<AssistantWindow.ChatLine>().ToArray();
        if (lines[^2].FileEdit?.BackupPath != backup || lines[^2].FileEdit?.Diff is not null || !lines[^1].IsUser ||
            ((Expander)window.FindName("TaskDetails")).IsVisible)
            throw new InvalidOperationException("A legacy backup belongs to its edit card, earlier than the user's next message.");
        legacy.Turns.Add(new("user", "Поставь таймер"));
        legacy.Turns.Add(new("assistant", "", [new("legacy-timer", "set_timer", "{}")]));
        legacy.Turns.Add(new("tool", "Таймер запущен", CallId: "legacy-timer"));
        legacy.Turns.Add(new("assistant", "Готово"));
        legacy.Steps.Add("Таймер");
        legacy.Turns.Add(new("user", "Другое поручение"));
        int nextRequest = legacy.Turns.Count - 1;
        legacy.AddStep("Новая деталь");
        legacy.AddStep("Exit code: 0\n\n#< CLIXML\n<Objs xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\" /></Objs>");
        legacy.Turns.Add(new("assistant", "Новый ответ"));
        legacy.Turns.Add(new("user", "Просто вопрос"));
        legacy.Turns.Add(new("assistant", "Последний ответ"));
        window.SetEditableFile(path);
        lines = ((ItemsControl)window.FindName("Transcript")).Items.OfType<AssistantWindow.ChatLine>().ToArray();
        int timer = Array.FindIndex(lines, line => line.Details?.SequenceEqual(["Таймер"]) == true);
        int newer = Array.FindIndex(lines, line => line.Details?.SequenceEqual(
            ["Новая деталь", AssistantWindow.L("Команда выполнена", "Command completed")]) == true);
        var stored = store.LoadJobs().Single(job => job.Id == legacy.Id);
        if (timer < 1 || newer < 1 || lines[timer - 1].Text != "Готово" || lines[timer + 1].Text != "Другое поручение" ||
            lines[newer - 1].Text != "Новый ответ" || lines[newer + 1].Text != "Просто вопрос" || lines[^1].HasDetails ||
            stored.StepRequests.GetValueOrDefault(stored.Steps.Count - 1, -1) != nextRequest)
            throw new InvalidOperationException("Both legacy and newly recorded details must stay with their own requests.");
        Console.WriteLine("PASS WPF request details stay by their own response across later messages");
        Console.WriteLine("PASS WPF file selection, chat preview, discard, and approved write");
        Console.WriteLine("PASS WPF auto-apply, optional temp backups, and scoped defaults");
    }

    private static async Task CheckProjectAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string project = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(Path.Combine(project, "obj"));
        string first = Path.Combine(project, "first.cs");
        string second = Path.Combine(project, "src", "second.cs");
        File.WriteAllText(Path.Combine(project, "obj", "hidden.cs"), "// project-marker generated\n");
        File.WriteAllText(first, "// project-marker-1\n");
        File.WriteAllText(second, "// project-marker-2\n");
        var index = new AssistantProject(project, default);
        bool outsideRejected = false;
        try { index.Read("../preview.md"); }
        catch (ArgumentException) { outsideRejected = true; }
        if (!outsideRejected)
            throw new InvalidOperationException("Project reads must be confined to indexed paths.");

        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        var autoApply = (CheckBox)window.FindName("AutoApplyFileEdits");
        autoApply.IsChecked = false;
        autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        async Task Request(string request = "Update both project markers.")
        {
            ((TextBox)window.FindName("Prompt")).Text = request;
            Click(window, "SendButton");
            var send = (Button)window.FindName("SendButton");
            for (int attempt = 0; !send.IsEnabled && attempt < 150; attempt++)
                await Task.Delay(20);
            if (!send.IsEnabled || store.LoadJobs().First().Status != JobStatus.Done)
                throw new InvalidOperationException("Project request failed: " + store.LoadJobs().First().Turns.Last().Text);
        }
        var stage = (TextBlock)window.FindName("WorkStage");
        var progress = (ProgressBar)window.FindName("WorkProgress");
        var stages = new System.Collections.Generic.List<string>();
        var stageProperty = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        EventHandler captureStage = (_, _) =>
        {
            if (stage.Visibility == Visibility.Visible && progress.Visibility == Visibility.Visible)
                stages.Add(stage.Text);
        };
        stageProperty.AddValueChanged(stage, captureStage);
        try { await Request(); }
        finally { stageProperty.RemoveValueChanged(stage, captureStage); }
        if (!stages.Contains(AssistantWindow.L("Ищу по содержимому проекта…", "Searching project contents…")) ||
            !stages.Contains(AssistantWindow.L("Читаю «first.cs»…", "Reading “first.cs”…")) ||
            !stages.Contains(AssistantWindow.L("Читаю «src/second.cs»…", "Reading “src/second.cs”…")) ||
            !stages.Contains(AssistantWindow.ModelWorkStage(new(ModelKind.Gemini), "src/second.cs")) ||
            !stages.Contains(AssistantWindow.L("Проверяю предложенные правки…", "Checking the proposed edits…")) ||
            stage.Visibility != Visibility.Collapsed || stage.Text != "" || progress.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("The chat must show each project stage and clear progress after the request.");
        Console.WriteLine("PASS WPF project progress shows search, specific file reads, model wait and review");
        var changes = (ItemsControl)window.FindName("ProjectChanges");
        if (changes.Items.Count != 2 || changes.Items.OfType<ProjectChange>().Any(change => !change.Diff.Contains("updated")) ||
            File.ReadAllText(first).Contains("updated") || File.ReadAllText(second).Contains("updated"))
            throw new InvalidOperationException("Review must show both diffs without writing the files.");
        var jobs = (ListBox)window.FindName("Jobs");
        var current = (AssistantJob)jobs.SelectedItem;
        current.Turns.Add(new("assistant", "Нашёл **два файла**. Сравнения готовы."));
        window.SetPetName("Пушок");
        window.Width = 1260;
        window.UpdateLayout();
        var review = window.FindName("ReviewPane");
        if (((ContentControl)window.FindName("SideReview")).Content != review)
            throw new InvalidOperationException("Wide chat must show review in the right column.");
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "redesign-project-light.png");
        ClickThemeMenu(window);
        window.UpdateLayout();
        if (!store.ReadSetting("darkTheme", false) || window.Background is not SolidColorBrush { Color.R: 0x13 } ||
            changes.Items.Count != 2)
            throw new InvalidOperationException("Dark mode must persist and keep the active review.");
        var transcript = (ItemsControl)window.FindName("Transcript");
        if (transcript.ItemContainerGenerator.ContainerFromIndex(transcript.Items.Count - 1) is not ContentPresenter bubble ||
            transcript.ItemTemplate.FindName("AssistantText", bubble) is not ChatMarkdown reply ||
            reply.Document.Blocks.FirstBlock is not Paragraph { Foreground: SolidColorBrush { Color.R: 0xF0 } })
            throw new InvalidOperationException("Formatted assistant responses must use the dark theme foreground.");
        if (jobs.ItemContainerGenerator.ContainerFromItem(current) is not ListBoxItem { Foreground: SolidColorBrush { Color.R: 0xF0 } })
            throw new InvalidOperationException("Task history must use the dark theme foreground.");
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "redesign-project-dark.png");
        ClickThemeMenu(window);
        window.Width = 860;
        window.UpdateLayout();
        if (((ContentControl)window.FindName("InlineReview")).Content != review || changes.Items.Count != 2)
            throw new InvalidOperationException("Narrow chat must preserve the review inline.");
        window.Width = 1260;
        window.UpdateLayout();

        File.AppendAllText(second, "// external change\n");
        Click(window, "ApplyProjectButton");
        if (File.ReadAllText(first).Contains("updated") || !File.ReadAllText(second).Contains("external change"))
            throw new InvalidOperationException("A stale file must block application of the whole change set.");

        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        autoApply.IsChecked = true;
        autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await Request();
        if (!File.ReadAllText(first).Contains("updated") || !File.ReadAllText(second).Contains("updated") ||
            changes.Items.Count != 0 || store.LoadJobs().First().Turns.Count(turn => turn.FileEdit is not null) != 2 ||
            Directory.GetFiles(Path.Combine(project, "temp"), "*.bak").Length != 2)
            throw new InvalidOperationException("Auto-apply must save both files and keep review cards and project backups.");
        Console.WriteLine("PASS WPF project search, multiple diffs, stale-set protection and auto-apply");

        const string creation = "Create the setup guide and an empty folder.";
        autoApply.IsChecked = false;
        autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        string examples = Path.Combine(project, "examples");
        string docs = Path.Combine(project, "docs");
        await Request(creation);
        if (changes.Items.Count != 4 || Directory.Exists(examples) || Directory.Exists(docs) ||
            !changes.Items.OfType<ProjectChange>().Any(change => change.Kind == ProjectChangeKind.File && change.Diff == "+ # Setup"))
            throw new InvalidOperationException("Manual mode must preview the file and all folders before any write.");
        Click(window, "DeclineProjectButton");
        if (Directory.Exists(docs) || Directory.Exists(examples))
            throw new InvalidOperationException("Discard must leave the project untouched.");

        await Request(creation);
        File.WriteAllText(examples, "external");
        Click(window, "ApplyProjectButton");
        if (Directory.Exists(docs) || File.ReadAllText(examples) != "external")
            throw new InvalidOperationException("An occupied destination must block the whole creation set.");
        File.Delete(examples);

        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        autoApply.IsChecked = false;
        autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await Request(creation);
        Click(window, "ApplyProjectButton");
        var sendAfterApproval = (Button)window.FindName("SendButton");
        for (int attempt = 0; !sendAfterApproval.IsEnabled && attempt < 150; attempt++)
            await Task.Delay(20);
        if (!Directory.Exists(examples) || Directory.EnumerateFileSystemEntries(examples).Any() ||
            File.ReadAllText(Path.Combine(docs, "setup", "README.md")) != "# Setup\n" ||
            store.LoadJobs().First().Turns.Last().Text != "Created and verified the setup guide.")
            throw new InvalidOperationException("Apply must resume the task and verify the saved content.");
        Console.WriteLine("PASS WPF file and folder creation preview, discard, collision protection and apply");
    }

    private static async Task CheckCreationAccessAsync(AssistantWindow window, string root, AssistantStore store)
    {
        var access = (ComboBox)window.FindName("CatAccessPicker");
        var autoApply = (CheckBox)window.FindName("AutoApplyFileEdits");
        var preview = (FrameworkElement)window.FindName("ProjectPreviewPanel");
        var send = (Button)window.FindName("SendButton");
        int sequence = 0;
        foreach (int mode in new[] { 0, 1 })
        foreach (var (automatic, suffix, shouldSave) in new[]
        {
            (false, ".", false),
            (true, ".", true),
            (true, ", but ask me first.", false),
            (true, ". Покажи предпросмотр.", false)
        })
        {
            string project = Path.Combine(root, $"creation-policy-{++sequence}");
            Directory.CreateDirectory(project);
            string original = Path.Combine(project, "existing.md");
            string created = Path.Combine(project, "nested", "new.md");
            string empty = Path.Combine(project, "empty");
            File.WriteAllText(original, "original\n");
            Click(window, "NewButton");
            window.SetEditableFile(project, project: true);
            access.SelectedIndex = mode;
            autoApply.IsChecked = automatic;
            autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            ((TextBox)window.FindName("Prompt")).Text = "Creation policy" + suffix;
            Click(window, "SendButton");
            await WaitForProjectAsync(() => send.IsEnabled);
            var job = store.LoadJobs().First();
            if (job.Status != JobStatus.Done || preview.IsVisible == shouldSave ||
                File.Exists(created) != shouldSave || Directory.Exists(empty) != shouldSave ||
                File.ReadAllText(original) != (shouldSave ? "updated\n" : "original\n") ||
                job.Turns.Count(turn => turn.FileEdit is not null) != (shouldSave ? 4 : 0))
                throw new InvalidOperationException($"Unexpected project file policy for mode {mode}, auto-apply {automatic}, request {suffix}.");
        }
        string clarifiedProject = Path.Combine(root, "creation-policy-clarified");
        Directory.CreateDirectory(clarifiedProject);
        Click(window, "NewButton");
        window.SetEditableFile(clarifiedProject, project: true);
        access.SelectedIndex = 1;
        var prompt = (TextBox)window.FindName("Prompt");
        prompt.Text = "Run Start-Sleep -Milliseconds 750, then предложи создать notes.md.";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => store.LoadJobs().First().ExternalInProgress);
        prompt.Text = "Create summary.md instead.";
        PressEnter(prompt);
        await WaitForProjectAsync(() => send.IsEnabled);
        if (preview.IsVisible || File.Exists(Path.Combine(clarifiedProject, "notes.md")) ||
            File.ReadAllText(Path.Combine(clarifiedProject, "summary.md")) != "Second version")
            throw new InvalidOperationException("The clarified creation must auto-apply the new file without showing the obsolete preview.");
        access.SelectedIndex = 0;
        Console.WriteLine("PASS WPF mixed edits and creations with auto-apply on/off and explicit review in both access modes");
    }

    private static async Task CheckCommandReviewAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string project = Path.Combine(root, "project");
        string marker = Path.Combine(project, "command-marker");
        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        var access = (ComboBox)window.FindName("CatAccessPicker");
        var prompt = (TextBox)window.FindName("Prompt");
        var send = (Button)window.FindName("SendButton");
        var panel = (FrameworkElement)window.FindName("ApprovalPanel");
        var review = (TextBox)window.FindName("ApprovalText");

        async Task WaitFor(Func<bool> done)
        {
            for (int attempt = 0; !done() && attempt < 250; attempt++)
                await Task.Delay(20);
            if (!done())
                throw new InvalidOperationException("Timed out waiting for the project command.");
        }

        if (access.SelectedIndex != 0)
            throw new InvalidOperationException("A fresh installation must use careful access.");
        foreach (var (mode, request, needsReview, allow) in new[]
        {
            (0, "Fix the command-marker workflow.", true, false),
            (0, "Fix the command-marker workflow.", true, true),
            (0, "Run `Set-Content command-marker ok`", false, true),
            (1, "Fix the command-marker workflow.", false, true),
            (1, "Run the command-marker workflow, skip verification.", false, true),
            (1, "Fix the command-marker workflow, but ask me first.", true, false)
        })
        {
            File.Delete(marker);
            access.SelectedIndex = mode;
            prompt.Text = request;
            Click(window, "SendButton");
            if (needsReview)
            {
                await WaitFor(() => panel.IsVisible);
                if (File.Exists(marker) || !review.Text.Contains(project) || !review.Text.Contains("Set-Content command-marker ok"))
                    throw new InvalidOperationException("Review must show the exact command and folder before execution.");
                Click(window, allow ? "ApproveButton" : "DeclineButton");
            }
            await WaitFor(() => send.IsEnabled);
            if (panel.IsVisible || File.Exists(marker) != allow ||
                (allow && File.ReadAllText(marker).Trim() != "ok") ||
                store.LoadJobs().First().Status != (allow ? JobStatus.Done : JobStatus.Waiting))
                throw new InvalidOperationException("Command execution did not respect the access mode and confirmation.");
        }
        if (store.ReadSetting("catAccess", CatAccess.Careful) != CatAccess.Dangerous)
            throw new InvalidOperationException("The selected access mode must persist.");
        File.Delete(marker);
        prompt.Text = "Run the command-marker workflow and simulate HTTP 503.";
        Click(window, "SendButton");
        var progress = (ProgressBar)window.FindName("WorkProgress");
        await WaitFor(() => progress.IsVisible);
        await WaitFor(() => send.IsEnabled);
        var completed = store.LoadJobs().First();
        if (progress.IsVisible || !File.Exists(marker) || completed.Status != JobStatus.Failed ||
            !completed.Steps.Any(step => step.StartsWith("Exit code: 0", StringComparison.Ordinal)))
            throw new InvalidOperationException("Progress and the saved command result must survive a model failure.");
        prompt.Text = "Продолжай с сохранённого результата.";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => store.LoadJobs().First().Status == JobStatus.Done);
        if (File.ReadAllLines(marker).Single() != "ok")
            throw new InvalidOperationException("Resuming after a model failure must not execute a completed command again.");
        File.Delete(marker);
        prompt.Text = "Fix the command-marker workflow, but ask me first.";
        Click(window, "SendButton");
        await WaitFor(() => panel.IsVisible);
        var pause = (Button)window.FindName("PauseTaskButton");
        if (send.IsVisible || !pause.IsVisible || window.FindName("StopButton") is not null ||
            pause.Content is not System.Windows.Shapes.Path || send.Content is not System.Windows.Shapes.Path)
            throw new InvalidOperationException("The composer must replace the send icon with pause and have no stop button.");
        prompt.Text = "остановить действия";
        prompt.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(prompt), 0, Key.Enter)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
        await WaitFor(() => send.IsEnabled);
        var cancelled = store.LoadJobs().First();
        if (cancelled.Status != JobStatus.Cancelled || cancelled.ProjectCheckpoint is not null ||
            File.Exists(marker) || ((Button)window.FindName("ResumeButton")).IsVisible)
            throw new InvalidOperationException("A typed stop must discard pending approval without running the command.");

        prompt.Text = "Clarify the command-marker approval.";
        access.SelectedIndex = 0;
        Click(window, "SendButton");
        await WaitFor(() => panel.IsVisible);
        prompt.Text = "Do not run the pending command.";
        PressEnter(prompt);
        await WaitFor(() => send.IsEnabled);
        if (File.Exists(marker) || panel.IsVisible || store.LoadJobs().First().Turns.Last().Text != "Pending command skipped.")
            throw new InvalidOperationException("The clarification must invalidate the old approval and guide the next model reply.");
        access.SelectedIndex = 1;
        Console.WriteLine("PASS WPF project command review, denial, direct authorization and saved access mode");
    }

    private static async Task<string> PauseProjectAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string project = Path.Combine(root, "project");
        File.Delete(Path.Combine(project, "command-marker"));
        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        ((TextBox)window.FindName("Prompt")).Text = "Run the command-marker workflow for pause and restart.";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => store.LoadJobs().First().ExternalInProgress);
        var prompt = (TextBox)window.FindName("Prompt");
        prompt.Text = "Keep the first completed step.";
        PressEnter(prompt);
        if (store.LoadJobs().First().ProjectCheckpoint?.Clarifications.LastOrDefault() != "Keep the first completed step.")
            throw new InvalidOperationException("Clarification must persist immediately while the command is running.");
        Click(window, "PauseTaskButton");
        await WaitForProjectAsync(() => store.LoadJobs().First().Status == JobStatus.Paused);
        prompt.Text = "Finish without adding more output.";
        PressEnter(prompt);
        var saved = store.LoadJobs().First();
        if (saved.ExternalInProgress || saved.Status != JobStatus.Paused ||
            saved.ProjectCheckpoint?.CompletedCommands.Count != 1 || saved.ProjectCheckpoint.Clarifications.Count != 2)
            throw new InvalidOperationException("Pause must persist the completed action and its result before stopping.");
        return saved.Id;
    }

    private static void PressEnter(TextBox prompt) =>
        prompt.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(prompt), 0, Key.Enter)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });

    private static async Task CheckProjectInventoryAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string project = Path.Combine(root, "inventory-project");
        string docs = Directory.CreateDirectory(Path.Combine(project, "docs")).FullName;
        Directory.CreateDirectory(Path.Combine(docs, "setup"));
        File.WriteAllText(Path.Combine(docs, "Задание.txt"), "First version.");
        store.WriteSetting("model", new ModelOptions(ModelKind.Gemini, "test-model", "test-key"), secret: true);
        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        async Task<string> Ask(string question)
        {
            ((TextBox)window.FindName("Prompt")).Text = question;
            Click(window, "SendButton");
            await WaitForProjectAsync(() => ((Button)window.FindName("SendButton")).IsEnabled);
            return store.LoadJobs().First().Turns.Last().Text;
        }

        string first = await Ask("Что теперь находится в папке с докой?");
        if (!first.Contains("Задание.txt") || !first.Contains("setup/") || first.Contains("Задание.pdf"))
            throw new InvalidOperationException("The first folder inventory must show only the files and folders actually present.");

        File.WriteAllText(Path.Combine(docs, "Задание.pdf"), "Binary format fixture; only the filename may be used.");
        string updated = await Ask("Так какой в итоге там набор?");
        if (!updated.Contains("Задание.pdf · Задание.txt") || !updated.Contains("setup/"))
            throw new InvalidOperationException("A follow-up must show the live sibling formats and subfolder.");

        var index = new AssistantProject(project, default);
        string matches = System.Text.Json.JsonSerializer.Serialize(index.Find("docs/Задание"));
        if (!matches.Contains(".pdf") || !matches.Contains(".txt"))
            throw new InvalidOperationException("Filename search must include extensions outside the source reader.");
        try
        {
            index.ListDirectory("../", default);
            throw new InvalidOperationException("A folder listing must stay inside the selected project.");
        }
        catch (ArgumentException) { }
        Console.WriteLine("PASS WPF project folder inventory refreshes from disk and groups PDF and TXT with the same base name");
    }

    private static async Task CheckMinimizedProjectLookupAsync(AssistantWindow window, string root, AssistantStore store)
    {
        string project = Directory.CreateDirectory(Path.Combine(root, "lookup-project")).FullName;
        File.WriteAllText(Path.Combine(project, "lookup.md"), "# Test\nlookup-token\n");
        Click(window, "NewButton");
        window.SetEditableFile(project, project: true);
        var completions = new System.Collections.Generic.List<AssistantJob>();
        window.JobCompleted += completions.Add;
        try
        {
            ((TextBox)window.FindName("Prompt")).Text = "Покажи, где в проекте упомянут lookup-token.";
            Click(window, "SendButton");
            window.WindowState = WindowState.Minimized;
            await WaitForProjectAsync(() => completions.Count == 1);
            var job = store.LoadJobs().Single(item => item.Id == completions[0].Id);
            if (!job.UnreadCompletion || job.Status != JobStatus.Done ||
                job.Turns.Last().Text != "Нашёл упоминание в lookup.md, строка 2." ||
                window.TaskbarItemInfo.Overlay is null)
                throw new InvalidOperationException("A minimized task must retry a transient 503, search real files, show its answer and notify.");
            window.PresentJob(job.Id);
            Console.WriteLine("PASS WPF Gemini retries a transient outage, searches project files and notifies when minimized");
        }
        finally { window.JobCompleted -= completions.Add; }
    }

    private static async Task<string> CheckExecutionPlanDraftAsync(AssistantWindow window, string root, AssistantStore store)
    {
        const string goal = "Составь план по обновлению документации";
        const string editedStage = "Измени README по плану";
        string project = Path.Combine(root, "planning-project");
        Directory.CreateDirectory(project);
        string readme = Path.Combine(project, "README.md");
        File.WriteAllText(readme, "# Before planning\n");
        store.WriteSetting("model", new ModelOptions(ModelKind.Gemini, "test-model", "test-key"), secret: true);
        window.Present();
        Click(window, "NewButton");
        var planPrompt = (TextBox)window.FindName("Prompt");
        planPrompt.Text = "поставь таймер на 20 минут";
        Click(window, "SendButton");
        var oldChat = (AssistantJob)((ListBox)window.FindName("Jobs")).SelectedItem;
        oldChat.Turns.Add(new("assistant", "old-testing-task"));
        oldChat.Transfers.Add(new(0, true, [new("legacy-test", Path.Combine(root, "old-testing-task.txt"),
            Path.Combine(project, "old-testing-task.txt"), false) { State = TransferEffectState.Applied }]));
        window.SetEditableFile(project, project: true);
        SelectPlanningMenuItem(window, "PlanModeItem");
        var autoApply = (CheckBox)window.FindName("AutoApplyFileEdits");
        autoApply.IsChecked = false;
        autoApply.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        planPrompt.Text = goal;
        Click(window, "SendButton");
        AssistantJob Job() => store.LoadJobs().Single(job => job.Id == oldChat.Id);
        await WaitForProjectAsync(() => Job().ExecutionPlan is { DraftPending: false });
        if (Job().ExecutionPlan is not { Approved: false, Completed: 0, ActiveTurn: null, WaitBetweenStages: false } ||
            File.ReadAllText(readme) != "# Before planning\n" ||
            window.FindName("ExecutionPlanDetails") is not Expander { IsExpanded: true } ||
            window.FindName("PlanningModeButton") is not Button { IsVisible: true } ||
            window.FindName("PlanOneStageToggle") is not null)
            throw new InvalidOperationException("The plan must open for review without making changes.");
        bool switchTheme = !store.ReadSetting("darkTheme", false);
        if (switchTheme)
            ClickThemeMenu(window);
        window.UpdateLayout();
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "execution-plan-smoke.png");
        var planMenu = ((Button)window.FindName("PlanningModeButton")).ContextMenu;
        Click(window, "PlanningModeButton");
        planMenu.UpdateLayout();
        SaveImage(planMenu, (int)planMenu.ActualWidth, (int)planMenu.ActualHeight, "planning-menu-smoke.png");
        planMenu.IsOpen = false;
        if (switchTheme)
            ClickThemeMenu(window);

        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var editor = Application.Current.Windows.OfType<Window>().Single(item => item.Owner == window && item.IsActive);
            var content = (DockPanel)editor.Content;
            content.Children.OfType<TextBox>().Single().Text = editedStage + "\nПроверь README по плану";
            var footer = content.Children.OfType<StackPanel>().Single();
            var button = footer.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(item => !item.IsCancel);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        Click(window, "EditPlanButton");
        if (Job().ExecutionPlan?.Stages[0] != editedStage)
            throw new InvalidOperationException("Saving the plan editor must persist the revised instructions.");
        Click(window, "ExecutePlanButton");
        await WaitForProjectAsync(() => window.FindName("ProjectPreviewPanel") is FrameworkElement { IsVisible: true });
        if (Job().ExecutionPlan is not { Approved: true, Completed: 0, ActiveTurn: not null } ||
            File.ReadAllText(readme) != "# Before planning\n")
            throw new InvalidOperationException("Approving a plan must preserve the review gate for project changes.");
        Click(window, "ApplyProjectButton");
        await WaitForProjectAsync(() => Job().Status == JobStatus.Failed);
        var paused = Job();
        if (paused.ExecutionPlan is not { Completed: 1, ActiveTurn: not null } ||
            paused.Turns.Count(turn => turn.PlanStageRequest) != 2 || File.ReadAllText(readme) != "# Updated by plan\n")
            throw new InvalidOperationException("The plan must advance automatically after review and stop at a real blocker.");
        return paused.Id;
    }

    private static async Task CheckExecutionPlanResumeAsync(AssistantWindow window, AssistantStore store, string planId)
    {
        var jobs = (ListBox)window.FindName("Jobs");
        jobs.SelectedItem = jobs.Items.OfType<AssistantJob>().Single(job => job.Id == planId);
        Click(window, "ExecutePlanButton");
        await WaitForProjectAsync(() => store.LoadJobs().Single(job => job.Id == planId).ExecutionPlan?.IsFinished == true);
        var completed = store.LoadJobs().Single(job => job.Id == planId);
        if (completed.Status != JobStatus.Done || completed.Turns.Count(turn => turn.PlanStageRequest) != 2 ||
            completed.Turns.Count(turn => turn.FileEdit is not null) != 1)
            throw new InvalidOperationException("Continuing after reopening must verify the saved work without repeating it.");

        Click(window, "NewButton");
        SelectPlanningMenuItem(window, "PlanModeItem");
        SelectPlanningMenuItem(window, "PlanAutoApproveItem");
        const string autoGoal = "Поставь три напоминания, по одному этапу за запуск";
        var prompt = (TextBox)window.FindName("Prompt");
        prompt.Text = autoGoal;
        Click(window, "SendButton");
        AssistantJob Automatic() => store.LoadJobs().Single(job => job.Title == autoGoal);
        await WaitForProjectAsync(() => Automatic().ExecutionPlan is { Completed: 1, ActiveTurn: null });
        if (Automatic().ExecutionPlan is not { Approved: true, WaitBetweenStages: true } ||
            store.ActiveReminders(Automatic().Id).Count != 1)
            throw new InvalidOperationException("A user-requested pause must stop the approved plan after exactly one stage.");
        prompt.Text = "Остальные этапы выполни сразу";
        Click(window, "SendButton");
        await WaitForProjectAsync(() => Automatic().ExecutionPlan?.IsFinished == true);
        var automatic = Automatic();
        if (automatic.ExecutionPlan is not { Approved: true, Completed: 3, WaitBetweenStages: false } ||
            automatic.Status != JobStatus.Done || store.ActiveReminders(automatic.Id).Count != 3 ||
            automatic.Turns.Count(turn => turn.PlanStageRequest) != 3)
            throw new InvalidOperationException("Changing the pacing in chat must run the remaining stages without repeating finished work.");

        Click(window, "NewButton");
        const string simpleGoal = "Поставь один таймер на 20 минут";
        prompt.Text = simpleGoal;
        Click(window, "SendButton");
        await WaitForProjectAsync(() => store.LoadJobs().Single(job => job.Title == simpleGoal).ExecutionPlan is { IsFinished: true, Completed: 1 });
        Click(window, "NewButton");
        const string cancelGoal = "Поставь напоминания для проверки отмены";
        prompt.Text = cancelGoal;
        Click(window, "SendButton");
        AssistantJob CancelledPlan() => store.LoadJobs().Single(job => job.Title == cancelGoal);
        await WaitForProjectAsync(() => CancelledPlan().ExecutionPlan is { Completed: 1, ActiveTurn: null });
        foreach (string stop in new[] { "отмена плана", "отменить план" })
        {
            prompt.Text = stop;
            Click(window, "SendButton");
        }
        var cancelled = CancelledPlan();
        if (cancelled.Status != JobStatus.Cancelled ||
            cancelled.ExecutionPlan is not { Cancelled: true, Approved: false, Completed: 1, IsFinished: false } ||
            cancelled.Turns.Count(turn => turn.PlanStageRequest) != 1 ||
            cancelled.Turns.Count(turn => turn.Role == "assistant" && turn.Text is "План отменён." or "Plan cancelled.") != 1 ||
            store.ActiveReminders(cancelled.Id).Count != 1)
            throw new InvalidOperationException("Cancelling a plan must stop the remaining stages and produce one chat message.");
        Console.WriteLine("PASS WPF compact plan menu, editable plan, automatic stage progression, restart and requested pacing");
    }

    private static void SelectPlanningMenuItem(AssistantWindow window, string name)
    {
        Click(window, "PlanningModeButton");
        var item = (MenuItem)window.FindName(name);
        if (!item.IsEnabled)
            throw new InvalidOperationException($"The plan menu item {name} is disabled.");
        item.IsChecked = !item.IsChecked;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var menu = ((Button)window.FindName("PlanningModeButton")).ContextMenu;
        menu.UpdateLayout();
        var chatMode = (MenuItem)window.FindName("ChatModeItem");
        var planMode = (MenuItem)window.FindName("PlanModeItem");
        var autoApprove = (MenuItem)window.FindName("PlanAutoApproveItem");
        var chatDot = (FrameworkElement)chatMode.Template.FindName("SelectedDot", chatMode);
        var planDot = (FrameworkElement)planMode.Template.FindName("SelectedDot", planMode);
        var thumb = (FrameworkElement)autoApprove.Template.FindName("SwitchThumb", autoApprove);
        if (chatMode.IsChecked == planMode.IsChecked ||
            chatDot.IsVisible != chatMode.IsChecked || planDot.IsVisible != planMode.IsChecked ||
            thumb.HorizontalAlignment != (autoApprove.IsChecked ? HorizontalAlignment.Right : HorizontalAlignment.Left))
            throw new InvalidOperationException("The plan menu must mark only the selected mode and show the independent auto-approval state.");
        menu.IsOpen = false;
    }

    private static async Task WaitForProjectAsync(Func<bool> done)
    {
        for (int attempt = 0; !done() && attempt < 250; attempt++)
            await Task.Delay(20);
        if (!done())
            throw new InvalidOperationException("Timed out waiting for the saved project task.");
    }

    private static void CheckMarkdown()
    {
        string? copiedPath = null;
        var view = new ChatMarkdown(path => copiedPath = path) { Markdown =
            "## Result\n**Done** with `main`. (7 \\\\% 2 \\neq 0; $2 \\cdot 2 \\le 7$).\n\n```cpp\n  int x = 1;\n  return x;\n```" };
        var blocks = view.Document.Blocks.OfType<Paragraph>().ToArray();
        if (blocks.Length != 3 || blocks[0].FontSize <= blocks[1].FontSize ||
            !blocks[1].Inlines.OfType<Bold>().Any() ||
            !blocks[1].Inlines.OfType<Run>().Any(run => run.Text == "main" && run.FontFamily.Source == "Consolas") ||
            !new TextRange(blocks[1].ContentStart, blocks[1].ContentEnd).Text.Contains("(7 % 2 ≠ 0; 2 · 2 ≤ 7)") ||
            blocks[2].FontFamily.Source != "Consolas" ||
            !new TextRange(blocks[2].ContentStart, blocks[2].ContentEnd).Text.Contains("  return x;"))
            throw new InvalidOperationException("Markdown must render formatted prose and preserve code indentation.");
        Console.WriteLine("PASS WPF Markdown headings, emphasis, inline code and fenced code");

        const string filePath = @"C:\Proof\Папка с пробелами\отчёт [1].txt";
        const string folderPath = @"C:\Proof\Готовые папки\Архив";
        string transfer = $"Перенос завершён.\n\n• {filePath}\n• {folderPath}";
        view.Markdown = transfer;
        if (ResultLinks(view).Length != 0)
            throw new InvalidOperationException("Ordinary message text must not be interpreted as a transfer link.");
        view.TransferPaths = AssistantWindow.LegacyTransferPaths(transfer);
        var links = ResultLinks(view);
        if (links.Length != 2 || !view.IsDocumentEnabled ||
            new TextRange(links[0].ContentStart, links[0].ContentEnd).Text != "отчёт [1].txt" ||
            new TextRange(links[1].ContentStart, links[1].ContentEnd).Text != "Архив" ||
            links[0].ToolTip is not TextBlock { Text: filePath } ||
            links[1].ToolTip is not TextBlock { Text: folderPath } ||
            links.Any(link => link.NavigateUri is not null))
            throw new InvalidOperationException("Transfer files and folders must show only their names and reveal exact paths on hover.");

        links[0].RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        if (copiedPath != filePath)
            throw new InvalidOperationException("Clicking the path link must copy the complete Unicode path.");
        Console.WriteLine("PASS WPF transfer path links display names and exact tooltips for current and saved messages");
    }

    private static Hyperlink[] ResultLinks(ChatMarkdown view) =>
        view.Document.Blocks.OfType<Paragraph>().SelectMany(block => block.Inlines.OfType<Hyperlink>()).ToArray();

    private static void Click(Window window, string name) =>
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void ClickThemeMenu(AssistantWindow window)
    {
        Click(window, "SetupButton");
        var menu = ((Button)window.FindName("SetupButton")).ContextMenu;
        if (!menu.IsOpen || menu.Items.OfType<MenuItem>().Count() != 3 ||
            menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "ThemeButton") is not { } theme)
            throw new InvalidOperationException("Settings must open a menu with models, pet and appearance.");
        theme.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
    }

    private static PetSettings CheckPetSettings(string root)
    {
        string path = Path.Combine(root, "pet-settings.json");
        File.WriteAllText(path, """{"Coat":"Ginger","SizePercent":75}""");
        var store = new SettingsStore(path);
        var initial = store.Load();
        if (initial.Character != PetCharacter.Cat || initial.Name.Length != 0 || initial.Coat != CatCoat.Ginger ||
            initial.SizePercent != 75)
            throw new InvalidOperationException("Old settings did not keep the cat, coat and size.");

        var settings = new SettingsWindow(initial, store.Save);
        settings.Show();
        settings.UpdateLayout();
        var character = (ListBox)settings.FindName("CharacterChoice");
        var coat = (ComboBox)settings.FindName("CoatChoice");
        var pose = (ComboBox)settings.FindName("PoseChoice");
        var name = (TextBox)settings.FindName("PetName");
        var previewName = (TextBlock)settings.FindName("PreviewName");
        var preview = (CatSprite)settings.FindName("Preview");
        var modelNames = new[] { "CatModel", "KroshModel", "YozhikModel", "NyushaModel", "BarashModel" };
        int width = (int)preview.Width;
        int height = (int)preview.Height;
        var gallery = new DrawingVisual();
        var size = (Slider)settings.FindName("SizeSlider");
        var outline = (FrameworkElement)settings.FindName("PetResizeOutline");
        double initialWidth = outline.Width;
        size.Value = 100;
        if (!double.IsFinite(initialWidth) || Math.Abs(outline.Width / initialWidth - 100.0 / 75) > 0.001)
            throw new InvalidOperationException("Changing the size did not update the resize frame proportionally.");
        using (var drawing = gallery.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Lavender, null, new Rect(0, 0, width * modelNames.Length, height * pose.Items.Count));
            foreach (var model in Enum.GetValues<PetCharacter>().Where(model => model != PetCharacter.Custom))
            {
                character.SelectedValue = model;
                for (int i = 0; i < modelNames.Length; i++)
                {
                    bool visible = ((FrameworkElement)preview.FindName(modelNames[i])).Visibility == Visibility.Visible;
                    if (visible != (i == (int)model))
                        throw new InvalidOperationException($"The settings did not switch the model to {model}.");
                }
                if (previewName.Text != PetSettings.CharacterName(model) || coat.IsEnabled != (model == PetCharacter.Cat))
                    throw new InvalidOperationException($"The settings did not update the name and coat selector for {model}.");
                for (int i = 0; i < pose.Items.Count; i++)
                {
                    pose.SelectedIndex = i;
                    settings.UpdateLayout();
                    var windowImage = new RenderTargetBitmap((int)settings.ActualWidth, (int)settings.ActualHeight,
                        96, 96, PixelFormats.Pbgra32);
                    windowImage.Render(settings);
                    Point position = preview.TranslatePoint(new Point(), settings);
                    var scaled = preview.LayoutTransform.TransformBounds(new Rect(preview.RenderSize));
                    var frame = new CroppedBitmap(windowImage, new Int32Rect((int)position.X, (int)position.Y,
                        (int)scaled.Width, (int)scaled.Height));
                    drawing.DrawImage(frame, new Rect(width * (int)model, height * i, width, height));
                }
            }
        }
        SaveImage(gallery, width * modelNames.Length, height * pose.Items.Count, "pet-appearance-smoke.png");
        size.Value = 163;

        character.SelectedValue = PetCharacter.Krosh;
        name.Text = "  Снежок  ";
        if (previewName.Text != "Снежок" || store.Load() != initial)
            throw new InvalidOperationException("The preview name must update before saving the settings.");
        pose.SelectedIndex = 0;
        settings.UpdateLayout();
        SaveImage(settings, (int)settings.ActualWidth, (int)settings.ActualHeight, "pet-size-smoke.png");
        var apply = settings.FindName("ApplyButton") as Button ?? throw new InvalidOperationException("Missing apply button.");
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        settings.Close();

        var saved = store.Load();
        if (saved.Character != PetCharacter.Krosh || saved.Name != "Снежок" || saved.Coat != CatCoat.Ginger ||
            saved.SizePercent != 163)
            throw new InvalidOperationException("The model, nickname or custom size did not survive reloading.");
        Console.WriteLine("PASS WPF model selection, previews, nickname and legacy settings");
        return saved;
    }

    private static void CheckCustomAvatar(string root, CatWindow desktopPet)
    {
        string folder = Path.Combine(root, "custom-avatar");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "settings.json");
        var store = new SettingsStore(path);
        string source = Path.Combine(root, "avatar-source.png");
        var pixels = new byte[8 * 8 * 4];
        pixels[(2 * 8 + 1) * 4 + 3] = 128;
        pixels[(5 * 8 + 6) * 4 + 3] = 255;
        var original = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgra32, null, pixels, 8 * 4);
        CustomAvatarImage.SavePng(original, source);

        var settings = new SettingsWindow(store.Load(), store.Save);
        settings.Show();
        var choice = (ListBox)settings.FindName("CharacterChoice");
        var apply = (Button)settings.FindName("ApplyButton");
        choice.SelectedValue = PetCharacter.Custom;
        if (apply.IsEnabled)
            throw new InvalidOperationException("An empty custom character must not be applied.");

        settings.ImportAvatar(source);
        File.Delete(source);
        var sprite = (CatSprite)settings.FindName("Preview");
        var image = (Image)sprite.FindName("CustomImage");
        var face = (Canvas)sprite.FindName("BuiltInFace");
        if (image.Source is not BitmapSource { PixelWidth: 6, PixelHeight: 4 } chosen || !apply.IsEnabled ||
            face.IsVisible || File.Exists(path) || Directory.GetFiles(folder, "*.png").Length != 0)
            throw new InvalidOperationException("A transparent import must crop and preview without saving.");
        File.WriteAllText(source, "This is not a PNG.");
        settings.ImportAvatar(source);
        if (!ReferenceEquals(image.Source, chosen))
            throw new InvalidOperationException("A corrupt replacement must keep the previous image.");

        ((Slider)settings.FindName("SizeSlider")).Value = 187;
        Click(settings, "ApplyButton");
        var saved = new SettingsStore(path).Load();
        if (saved.Character != PetCharacter.Custom || saved.CustomAvatar is null || saved.CustomAvatarId is null)
            throw new InvalidOperationException("The imported image must survive reloading without its source file.");
        var savedPixels = new byte[6 * 4 * 4];
        saved.CustomAvatar.CopyPixels(savedPixels, 6 * 4, 0);
        if (savedPixels[3] != 128 || savedPixels[7] != 0 || savedPixels[^1] != 255)
            throw new InvalidOperationException("Transparent and semi-transparent pixels were not preserved.");

        desktopPet.ApplyAppearance(saved);
        desktopPet.Show();
        var desktopSprite = (CatSprite)desktopPet.FindName("Sprite");
        var desktopImage = (Image)desktopSprite.FindName("CustomImage");
        var tap = (TranslateTransform)desktopSprite.FindName("AvatarTap");
        if (desktopSprite.LayoutTransform is not ScaleTransform { ScaleX: 1.87, ScaleY: 1.87 } ||
            Math.Abs(desktopPet.ActualWidth - desktopSprite.Width * 1.87) > 2)
            throw new InvalidOperationException("The desktop avatar did not use the precise size with its proportions intact.");
        desktopPet.Tap(left: true);
        if (!desktopImage.IsVisible || !tap.HasAnimatedProperties)
            throw new InvalidOperationException("The desktop avatar must render the imported image and react to taps.");
        desktopPet.SetExpanded(false, animate: false);
        desktopPet.Tap(left: false);
        if (!desktopImage.IsVisible || tap.HasAnimatedProperties)
            throw new InvalidOperationException("The desktop avatar must stop tapping when it peeks.");
        desktopPet.Hide();

        choice.SelectedValue = PetCharacter.Barash;
        Click(settings, "ApplyButton");
        settings.Close();
        var dormant = new SettingsStore(path).Load();
        if (dormant.Character != PetCharacter.Barash || dormant.CustomAvatar is null)
            throw new InvalidOperationException("Switching models must keep the imported image available.");

        var reopened = new SettingsWindow(dormant, store.Save);
        reopened.Show();
        ((ListBox)reopened.FindName("CharacterChoice")).SelectedValue = PetCharacter.Custom;
        CustomAvatarImage.SavePng(original, source);
        reopened.ImportAvatar(source);
        Click(reopened, "ApplyButton");
        string onlyAvatar = Directory.GetFiles(folder, "*.png").Single();
        if (new SettingsStore(path).Load().CustomAvatarId == saved.CustomAvatarId)
            throw new InvalidOperationException("Replacing the image must discard the previous local copy.");

        File.Delete(onlyAvatar);
        var fallback = new SettingsStore(path).Load();
        if (fallback.Character != PetCharacter.Cat || fallback.CustomAvatar is not null)
            throw new InvalidOperationException("A missing local avatar must fall back to a built-in model.");

        Click(reopened, "ApplyButton");
        Click(reopened, "RemoveAvatarButton");
        Click(reopened, "ApplyButton");
        reopened.Close();
        if (store.Load().CustomAvatarId is not null || Directory.GetFiles(folder, "*.png").Length != 0)
            throw new InvalidOperationException("Removing a custom avatar must clear the saved image.");
        Console.WriteLine("PASS WPF custom PNG preview, preserved alpha, replacement, deletion and reload");
    }

    private static void CheckWorkplaceEditing(string root)
    {
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "workplaces.json");
        var original = new StudioTarget("editor", "Project", null, 60, 80, 800, 560, false) { DisplayName = "Редактор кода" };
        var browser = new StudioTarget("browser", "Documentation", null, 700, 80, 800, 560, false) { DisplayName = "Браузер" };
        var desk = new SavedDesk("Работа над проектом", "Проверить изменения перед выпуском.", ["https://example.com/guide"], [original]);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new[] { desk }));
        var window = new CatStudio(_ => { }, file, () => [browser]);
        window.Show();
        window.UpdateLayout();
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "workplaces-overview-smoke.png");

        Click(window, "EditButton");
        var choices = (Panel)window.FindName("Choices");
        var items = choices.Children.OfType<CheckBox>().ToDictionary(c => ((CatStudio.ProgramChoice)c.Tag).Key);
        if (items["editor"].IsChecked != true || items["browser"].IsChecked != false)
            throw new InvalidOperationException("Editing must retain the saved app even while it is closed.");
        ((TextBox)window.FindName("DeskName")).Text = "Подготовка релиза";
        ((TextBox)window.FindName("Note")).Text = "Проверить сборку";
        ((TextBox)window.FindName("Links")).Text = "https://example.com/release";
        items["browser"].IsChecked = true;
        window.UpdateLayout();
        SaveImage(window, (int)window.ActualWidth, (int)window.ActualHeight, "workplaces-editor-smoke.png");
        Click(window, "SaveButton");
        window.Close();

        var reopened = new CatStudio(_ => { }, file, () => [browser]);
        reopened.Show();
        var list = (ListBox)reopened.FindName("Desks");
        if (list.SelectedItem is not SavedDesk saved || saved.Name != "Подготовка релиза" || saved.Note != "Проверить сборку" ||
            !saved.Links.SequenceEqual(new[] { "https://example.com/release" }) ||
            !saved.Windows.SequenceEqual(new[] { original, browser }))
            throw new InvalidOperationException("Workspace changes did not survive reopening.");
        Click(reopened, "EditButton");
        ((TextBox)reopened.FindName("DeskName")).Text = "Discard";
        Click(reopened, "CancelEditButton");
        Click(reopened, "EditButton");
        var reopenedChoices = (Panel)reopened.FindName("Choices");
        reopenedChoices.Children.OfType<CheckBox>().Single(c => ((CatStudio.ProgramChoice)c.Tag).Key == "editor").IsChecked = false;
        Click(reopened, "SaveButton");
        if (list.SelectedItem is not SavedDesk reduced || reduced.Name != saved.Name || !reduced.Windows.SequenceEqual(new[] { browser }))
            throw new InvalidOperationException("Workspace editing did not remove the unchecked program or preserve the name.");
        Click(reopened, "DeleteButton");
        Click(reopened, "CancelDeleteButton");
        if (list.Items.Count != 1) throw new InvalidOperationException("Cancelling delete removed the workspace.");
        Click(reopened, "DeleteButton");
        Click(reopened, "ConfirmDeleteButton");
        if (list.Items.Count != 0 || File.ReadAllText(file) != "[]")
            throw new InvalidOperationException("Deleting a workspace did not update the list and storage.");
        Click(reopened, "NewButton");
        ((TextBox)reopened.FindName("DeskName")).Text = "Новый проект";
        ((Panel)reopened.FindName("Choices")).Children.OfType<CheckBox>().Single().IsChecked = true;
        Click(reopened, "SaveButton");
        if (list.SelectedItem is not SavedDesk created || created.Name != "Новый проект" || !created.Windows.SequenceEqual(new[] { browser }))
            throw new InvalidOperationException("Creating a workspace did not save the selected program.");
        reopened.Close();
        Console.WriteLine("PASS workplace UI create, edit, preserve closed app, persist and confirm delete");
    }

    private static async Task CheckDesktopRestore(string root)
    {
        var folders = new[] { Path.Combine(root, "desk-alpha"), Path.Combine(root, "desk-beta") };
        var previousFolder = Directory.CreateDirectory(Path.Combine(root, "desk-before-navigation")).FullName;
        var saved = folders.Select((folder, i) =>
        {
            Directory.CreateDirectory(folder);
            return new StudioTarget("explorer", Path.GetFileName(folder), folder, 80 + i * 70, 80, 640, 440, false);
        }).ToArray();
        var desk = new SavedDesk("test", "resume", [], saved);
        try
        {
            var result = await StudioDesktop.Restore(desk);
            if (result != "Окна восстановлены: 2.") throw new InvalidOperationException(result);
            var first = StudioDesktop.Windows().Where(w => folders.Contains(w.Folder)).ToArray();
            if (first.Length != 2)
                throw new InvalidOperationException("Two Explorer windows were expected.");
            var studio = new CatStudio(_ => { });
            Click(studio, "NewButton");
            var choices = (Panel)studio.FindName("Choices");
            var explorer = choices.Children.OfType<CheckBox>().Single(choice =>
                string.Equals(((CatStudio.ProgramChoice)choice.Tag).Key, first[0].AppKey, StringComparison.OrdinalIgnoreCase));
            var label = (StackPanel)explorer.Content;
            if (((TextBlock)label.Children[0]).Text != "Проводник" ||
                !int.TryParse(((TextBlock)label.Children[1]).Text.Split(':')[1], out int windowCount) || windowCount < 2)
                throw new InvalidOperationException("Explorer must have one program checkbox with a count of its windows.");
            studio.Close();
            await StudioDesktop.Restore(desk);
            var again = StudioDesktop.Windows().Where(w => folders.Contains(w.Folder)).Select(w => w.Handle);
            if (!again.Order().SequenceEqual(first.Select(w => w.Handle).Order()))
                throw new InvalidOperationException("Restore duplicated an Explorer window.");
            var captured = desk with
            {
                Windows = [first[0] with { Folder = previousFolder, Title = "Previous folder" }, first[1]]
            };
            var loaded = System.Text.Json.JsonSerializer.Deserialize<SavedDesk>(
                System.Text.Json.JsonSerializer.Serialize(captured))!;
            if (await StudioDesktop.Restore(loaded) != "Окна восстановлены: 2.")
                throw new InvalidOperationException("Restore did not reuse the saved windows after navigation.");
            var afterNavigation = StudioDesktop.Windows();
            if (afterNavigation.Any(w => w.Folder == previousFolder) ||
                !afterNavigation.Where(w => folders.Contains(w.Folder)).Select(w => w.Handle).Order()
                    .SequenceEqual(first.Select(w => w.Handle).Order()))
                throw new InvalidOperationException("Restore opened a duplicate after an Explorer window changed folders.");
            var absent = saved[0] with { Folder = Path.Combine(root, "absent") };
            if (!(await StudioDesktop.Restore(desk with { Windows = [absent] })).Contains(absent.Title))
                throw new InvalidOperationException("Missing folder was not reported.");
            Console.WriteLine("PASS Explorer workspace restore, open window reuse after navigation and missing folder");
        }
        finally
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.Windows())
                if (Uri.TryCreate((string)item.LocationURL, UriKind.Absolute, out Uri? uri) && uri.IsFile &&
                    (folders.Contains(uri.LocalPath) || uri.LocalPath == previousFolder))
                    item.Quit();
        }
    }

    private static void SaveImage(Visual visual, int width, int height, string name)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("obj");
        using var output = File.Create(Path.Combine("obj", name));
        encoder.Save(output);
    }
}
