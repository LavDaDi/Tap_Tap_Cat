using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

internal sealed record InputOptions(string Chat = "Ctrl+Alt+Space", string Voice = "Ctrl+Alt+V", bool Dictation = false);

public partial class AssistantSetup : Window
{
    private readonly AssistantStore store;
    private readonly AssistantModels models;
    private readonly AssistantGoogle google;
    private readonly AssistantVoice voice;
    private readonly AssistantHotkeys hotkeys;
    private readonly CancellationTokenSource life = new();
    private readonly string bundledOAuth = Path.Combine(AppContext.BaseDirectory, "google-oauth.json");
    private bool busy;

    internal AssistantSetup(AssistantStore store, AssistantModels models, AssistantGoogle google,
        AssistantVoice voice, AssistantHotkeys hotkeys)
    {
        this.store = store;
        this.models = models;
        this.google = google;
        this.voice = voice;
        this.hotkeys = hotkeys;
        InitializeComponent();
        Title = L("Подключения Tap Tap Cat", "Tap Tap Cat connections");
        ModelHeading.Text = L("Модель", "Model");
        ModelLabel.Content = L("Название модели", "Model name");
        KeyLabel.Content = L("Ключ OpenAI", "OpenAI key");
        SaveModelButton.Content = L("Проверить и сохранить", "Test and save");
        ModelHelp.Text = L("Для Ollama запусти локальный сервис и установи модель с поддержкой инструментов.",
            "For Ollama, start its local service and install a model with tool support.");
        Provider.ItemsSource = new[] { L("Только локальные команды", "Local commands only"), "Ollama", "OpenAI" };
        var options = store.ReadSetting("model", new ModelOptions(), secret: true);
        Provider.SelectedIndex = (int)options.Kind;
        ModelName.Text = options.Model;
        ApiKey.Password = options.Key;
        ConnectButton.Content = File.Exists(bundledOAuth) ? L("Подключить Google", "Connect Google")
            : L("Подключить через OAuth JSON", "Connect with OAuth JSON");
        DisconnectButton.Content = L("Отключить", "Disconnect");
        KeysHeading.Text = L("Горячие клавиши и диктовка", "Hotkeys and dictation");
        ChatLabel.Content = L("Открыть текстовый чат", "Open text chat");
        VoiceLabel.Content = L("Удерживать для диктовки", "Hold to dictate");
        VoiceEnabled.Content = L("Включить диктовку с локальной моделью", "Enable dictation using a local model");
        SaveKeysButton.Content = L("Сохранить клавиши и диктовку", "Save hotkeys and dictation");
        var input = store.ReadSetting("input", new InputOptions());
        ChatKey.Text = input.Chat;
        VoiceKey.Text = input.Voice;
        VoiceEnabled.IsChecked = input.Dictation;
        Closing += (_, _) => life.Cancel();
        RefreshGoogle();
    }

    private void RefreshGoogle()
    {
        GoogleStatus.Text = google.IsConnected
            ? L($"Календарь: {(google.HasCalendar ? "доступен" : "нет доступа")}. Почта: {(google.HasMail ? "доступна" : "нет доступа")}.",
                $"Calendar: {(google.HasCalendar ? "enabled" : "unavailable")}. Mail: {(google.HasMail ? "enabled" : "unavailable")}.")
            : File.Exists(bundledOAuth) ? L("Вход откроется в браузере.", "Sign-in opens in the browser.")
                : L("Выбери JSON клиента Google OAuth типа Desktop app.", "Select a Google OAuth client JSON for a Desktop app.");
        DisconnectButton.IsEnabled = google.IsConnected;
    }

    private async void SaveModel(object sender, RoutedEventArgs e)
    {
        var kind = (ModelKind)Provider.SelectedIndex;
        var options = new ModelOptions(kind, ModelName.Text.Trim(), kind == ModelKind.OpenAI ? ApiKey.Password.Trim() : "");
        await PerformAsync(async () =>
        {
            await models.CheckAsync(options, life.Token);
            store.WriteSetting("model", options, secret: true);
        });
    }

    private async void ConnectGoogle(object sender, RoutedEventArgs e)
    {
        if (File.Exists(bundledOAuth))
        {
            await PerformAsync(() => google.ConnectAsync(bundledOAuth, life.Token));
            return;
        }
        var picker = new OpenFileDialog { Filter = "Google OAuth JSON|*.json" };
        if (!busy && picker.ShowDialog(this) == true)
            await PerformAsync(() => google.ConnectAsync(picker.FileName, life.Token));
    }

    private async void DisconnectGoogle(object sender, RoutedEventArgs e) =>
        await PerformAsync(() => google.DisconnectAsync(life.Token));

    private async void SaveKeys(object sender, RoutedEventArgs e)
    {
        var options = new InputOptions(ChatKey.Text.Trim(), VoiceKey.Text.Trim(), VoiceEnabled.IsChecked == true);
        await PerformAsync(async () =>
        {
            if (options.Dictation)
            {
                Status.Text = L("Загружаю модель диктовки…", "Downloading the dictation model…");
                await voice.PrepareAsync(life.Token);
            }
            hotkeys.Configure(options.Chat, options.Dictation ? options.Voice : null);
            store.WriteSetting("input", options);
        });
    }

    private async Task PerformAsync(Func<Task> work)
    {
        if (busy)
            return;
        busy = true;
        SaveModelButton.IsEnabled = SaveKeysButton.IsEnabled = ConnectButton.IsEnabled = DisconnectButton.IsEnabled = false;
        Status.Text = L("Проверяю…", "Checking…");
        try
        {
            await work();
            Status.Text = L("Сохранено.", "Saved.");
        }
        catch (OperationCanceledException) { Status.Text = L("Операция отменена или истекло время ожидания.", "Cancelled or timed out."); }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            busy = false;
            SaveModelButton.IsEnabled = SaveKeysButton.IsEnabled = ConnectButton.IsEnabled = true;
            RefreshGoogle();
        }
    }
}
