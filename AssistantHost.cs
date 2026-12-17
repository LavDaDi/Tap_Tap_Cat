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
    private readonly CancellationTokenSource life = new();
    private AssistantWindow? window;
    private string petName;
    private bool recording;
    private string? hotkeyError;

    internal AssistantHost(CatWindow cat, Action<string> notify, string petName)
    {
        this.notify = notify;
        this.petName = petName;
        store = AssistantStore.ForCurrentUser();
        models = new AssistantModels(http);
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

    internal void Open()
    {
        window ??= new AssistantWindow(store, runner, models, google, voice, hotkeys, petName);
        window.Present();
        if (hotkeyError is { } error)
        {
            window.SetVoiceState(error);
            hotkeyError = null;
        }
    }

    internal void SetPetName(string name)
    {
        if (petName == name)
            return;

        petName = name;
        window?.SetPetName(name);
    }

    private void CheckReminders()
    {
        var due = store.TakeDue(DateTimeOffset.UtcNow);
        if (due.Count > 0)
            notify(string.Join("\n", due));
    }

    private async void Dictate(int key)
    {
        if (recording)
            return;
        Open();
        recording = true;
        try
        {
            window!.SetVoiceState(AssistantWindow.L("Слушаю…", "Listening…"));
            string text = await voice.RecordAsync(() => AssistantHotkeys.IsHeld(key),
                () => window.SetVoiceState(AssistantWindow.L("Расшифровываю…", "Transcribing…")), life.Token);
            if (!life.IsCancellationRequested)
            {
                window.AddDictation(text);
                window.SetVoiceState(text.Length == 0 ? AssistantWindow.L("Речь не распознана.", "No speech detected.") : "");
            }
        }
        catch (Exception error)
        {
            if (!life.IsCancellationRequested)
                window!.SetVoiceState(error.Message);
        }
        finally { recording = false; }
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
