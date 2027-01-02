using System;
using System.Net.Http;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TapTapCat;

internal sealed class AssistantHost : IDisposable
{
    private readonly AssistantStore store;
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly AssistantHotkeys hotkeys;
    private readonly AssistantModels models;
    private readonly AssistantGoogle google;
    private readonly AssistantVoice voice;
    private readonly AssistantRunner runner;
    private readonly DispatcherTimer reminders;
    private readonly Action<string> notify;
    private readonly Action<string, Action> notifyCompletion;
    private readonly Action<nint> placeChat;
    private readonly Action openPetSettings;
    private readonly CancellationTokenSource life = new();
    private AssistantWindow? window;
    private PetSettings appearance;
    private CancellationTokenSource? recording;
    private string? hotkeyError;

    internal AssistantHost(CatWindow cat, Action<string> notify, Action<string, Action> notifyCompletion,
        Action<nint> placeChat, PetSettings appearance, Action openPetSettings)
    {
        this.notify = notify;
        this.notifyCompletion = notifyCompletion;
        this.placeChat = placeChat;
        this.openPetSettings = openPetSettings;
        this.appearance = appearance;
        store = AssistantStore.ForCurrentUser();
        DesktopTheme.Apply(store.ReadSetting("darkTheme", true));
        models = new AssistantModels(http) { IsPaused = store.ReadSetting("assistantPaused", false) };
        google = new AssistantGoogle(http, store);
        voice = new AssistantVoice(store.Root);
        runner = new AssistantRunner(store, models, google, TimeProvider.System, TimeZoneInfo.Local);
        hotkeys = new AssistantHotkeys(new WindowInteropHelper(cat).Handle, Open, Dictate);
        var input = store.ReadSetting("input", new InputOptions());
        try { hotkeys.Configure(input.Chat, input.Dictation && voice.IsReady ? input.Voice : null); }
        catch (ArgumentException error) { hotkeyError = error.Message; }
        reminders = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        reminders.Tick += (_, _) => CheckReminders();
        reminders.Start();
    }

    private AssistantWindow GetWindow()
    {
        if (window is null)
        {
            window = new AssistantWindow(store, runner, models, google, voice, hotkeys, appearance.DisplayName, openPetSettings);
            window.SetPetAppearance(appearance);
            window.JobCompleted += OnJobCompleted;
        }
        if (hotkeyError is { } error)
        {
            window.SetVoiceState(error);
            hotkeyError = null;
        }
        return window;
    }

    internal void Open() => GetWindow().Present();

    internal void OpenCompact() => GetWindow().PresentCompact(placeChat);

    internal void RestoreUnreadCompletions()
    {
        if (store.LoadJobs().Exists(job => job.UnreadCompletion))
            GetWindow().ShowUnreadCompletions();
    }

    private void OnJobCompleted(AssistantJob job)
    {
        window!.ShowUnreadCompletions();
        string id = job.Id;
        string title = job.Status == JobStatus.Failed
            ? AssistantWindow.L($"Ошибка в поручении «{job.Title}»", $"Task failed: {job.Title}") : job.Title;
        notifyCompletion(title, () => GetWindow().PresentJob(id));
    }

    internal bool IsPaused => models.IsPaused;

    internal bool TryHandleOpenAssistantNotice(string text, bool completion)
    {
        if (completion || window is not { IsAssistantOpen: true } visible)
            return false;
        visible.ShowDueReminders(text);
        return true;
    }

    internal void TogglePause()
    {
        bool paused = !models.IsPaused;
        models.IsPaused = paused;
        if (paused)
            recording?.Cancel();
        window?.RefreshPauseState();
        store.WriteSetting("assistantPaused", paused);
    }

    internal void SetAppearance(PetSettings value)
    {
        appearance = value;
        window?.SetPetAppearance(value);
    }

    private void CheckReminders()
    {
        var due = store.TakeDue(DateTimeOffset.UtcNow);
        if (due.Count > 0)
        {
            string text = string.Join("\n", due);
            if (!TryHandleOpenAssistantNotice(text, completion: false))
            {
                window?.RefreshPetReminder();
                notify(text);
            }
        }
    }

    private async void Dictate(int key)
    {
        if (recording is not null || IsPaused)
            return;
        if (window is not { IsVisible: true, IsCompact: true })
            Open();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        recording = cancellation;
        try
        {
            window!.SetVoiceState(AssistantWindow.L("Слушаю…", "Listening…"));
            string text = await voice.RecordAsync(() => AssistantHotkeys.IsHeld(key),
                () => window.SetVoiceState(AssistantWindow.L("Расшифровываю…", "Transcribing…")), cancellation.Token);
            if (!cancellation.IsCancellationRequested)
            {
                window.AddDictation(text);
                window.SetVoiceState(text.Length == 0 ? AssistantWindow.L("Речь не распознана.", "No speech detected.") : "");
            }
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested)
                window!.SetVoiceState(error.Message);
        }
        finally { recording = null; }
    }

    public void Dispose()
    {
        reminders.Stop();
        life.Cancel();
        hotkeys.Dispose();
        window?.Exit();
        http.Dispose();
        store.Dispose();
    }
}
