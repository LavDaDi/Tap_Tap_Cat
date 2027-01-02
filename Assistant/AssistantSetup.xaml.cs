using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
    private CancellationTokenSource? operation;
    private readonly string bundledOAuth = Path.Combine(AppContext.BaseDirectory, "google-oauth.json");
    private bool ready;
    private bool closed;
    private bool localAvailable;
    private LocalModel? recommendation;
    private readonly Dictionary<ModelKind, ModelOptions> cloudDrafts = [];
    private ModelKind cloudFieldsKind;
    private bool Busy => operation is not null;
    private ModelKind SelectedProvider => (ModelKind)Provider.SelectedIndex;

    internal AssistantSetup(AssistantStore store, AssistantModels models, AssistantGoogle google,
        AssistantVoice voice, AssistantHotkeys hotkeys)
    {
        this.store = store;
        this.models = models;
        this.google = google;
        this.voice = voice;
        this.hotkeys = hotkeys;
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopTheme.ApplyCaption(this);
        Title = L("Подключения Tap Tap Cat", "Tap Tap Cat connections");
        SetupHeading.Text = Title;
        ModelTab.Header = L("Модель", "Model");
        GoogleTab.Header = "Google";
        InputTab.Header = L("Управление", "Controls");
        GoogleHeading.Text = L("Google Календарь и Gmail", "Google Calendar and Gmail");
        ModelHeading.Text = L("Модель помощника", "Assistant model");
        GetKeyButton.Content = L("Получить ключ", "Get an API key");
        FindButton.Content = L("Проверить Ollama", "Check Ollama");
        CancelWorkButton.Content = L("Остановить", "Stop");
        Provider.ItemsSource = new[] { L("Таймеры и напоминания", "Timers and reminders"),
            L("Помощник на этом ПК", "Assistant on this PC"), L("Помощник через OpenAI", "Assistant with OpenAI"),
            L("Помощник через Google Gemini", "Assistant with Google Gemini") };
        var options = store.ReadSetting("model", new ModelOptions(), secret: true);
        Provider.SelectedIndex = (int)options.Kind;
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
        Closed += (_, _) => { closed = true; CancelOperation(); };
        Loaded += (_, _) => { if (!ready) { ready = true; ChangeProvider(); } };
        RefreshControls();
    }

    private void RefreshGoogle()
    {
        GoogleStatus.Text = google.IsConnected
            ? L($"Календарь: {(google.HasCalendar ? "доступен" : "нет доступа")}. Почта: {(google.HasMail ? "доступна" : "нет доступа")}.",
                $"Calendar: {(google.HasCalendar ? "enabled" : "unavailable")}. Mail: {(google.HasMail ? "enabled" : "unavailable")}.")
            : File.Exists(bundledOAuth) ? L("Вход откроется в браузере.", "Sign-in opens in the browser.")
                : L("Выбери JSON клиента Google OAuth типа Desktop app.", "Select a Google OAuth client JSON for a Desktop app.");
        DisconnectButton.IsEnabled = !Busy && google.IsConnected;
    }

    private void ChangeProvider(object sender, SelectionChangedEventArgs e) => ChangeProvider();

    private async void ChangeProvider()
    {
        if (!ready || Busy)
            return;

        LocalPanel.Visibility = SelectedProvider == ModelKind.Ollama ? Visibility.Visible : Visibility.Collapsed;
        string? cloudName = AssistantModels.CloudName(SelectedProvider);
        CloudPanel.Visibility = cloudName is null ? Visibility.Collapsed : Visibility.Visible;
        if (cloudName is not null)
            ShowCloudFields(SelectedProvider, cloudName);
        ModelHelp.Text = SelectedProvider switch
        {
            ModelKind.Ollama => L("Ответы и работа с файлами на этом компьютере. Мастер подберёт модель под свободную память. Для ответа используется процессор.",
                "Answers and file tasks run on this PC. Setup picks a model based on available memory. Inference uses the CPU."),
            ModelKind.OpenAI => L("Запросы обрабатываются в облаке. Использование API оплачивается отдельно от подписки ChatGPT.",
                "Requests are processed in the cloud. API billing is separate from ChatGPT subscriptions."),
            ModelKind.Gemini => L("Для бесплатного теста используй ключ проекта Free tier в Google AI Studio. Квота зависит от проекта и модели.",
                "For free testing, use a Free tier project key in Google AI Studio. Quotas depend on your project and model."),
            _ => L("Таймеры и напоминания готовы к работе без установки модели.", "Timers and reminders are ready without installing a model.")
        };
        ModelStatus.Text = "";
        RefreshControls();
        if (SelectedProvider == ModelKind.Ollama && !models.IsPaused)
            await PerformAsync(DiscoverLocalAsync, ModelStatus);
    }

    private static string DefaultCloudModel(ModelKind kind) =>
        kind == ModelKind.Gemini ? AssistantModels.DefaultGeminiModel : AssistantModels.DefaultOpenAIModel;

    private void ShowCloudFields(ModelKind kind, string provider)
    {
        if (cloudFieldsKind == kind)
            return;
        if (cloudFieldsKind != ModelKind.None)
            cloudDrafts[cloudFieldsKind] = new(cloudFieldsKind, ModelName.Text, ApiKey.Password);
        if (!cloudDrafts.TryGetValue(kind, out var options))
        {
            var active = store.ReadSetting("model", new ModelOptions(), secret: true);
            options = active.Kind == kind ? active :
                store.ReadSetting($"model-{kind}", new ModelOptions(kind, DefaultCloudModel(kind)), secret: true);
        }
        cloudFieldsKind = kind;
        ModelName.Text = options.Model;
        ApiKey.Password = options.Key;
        KeyLabel.Content = L($"Вставь API-ключ {provider}", $"Paste your {provider} API key");
        AdvancedModel.Header = L($"Выбрать другую модель {provider}", $"Choose a different {provider} model");
        AutomationProperties.SetName(ModelName, L($"Модель {provider}", $"{provider} model"));
    }

    internal void RefreshPauseState()
    {
        if (models.IsPaused)
            CancelOperation();
        RefreshControls();
        if (!models.IsPaused && SelectedProvider != ModelKind.None)
            ChangeProvider();
    }

    private void RefreshControls()
    {
        bool local = SelectedProvider == ModelKind.Ollama;
        bool modelEnabled = !Busy && !models.IsPaused;
        Provider.IsEnabled = !Busy;
        FindButton.IsEnabled = InstallButton.IsEnabled = DownloadButton.IsEnabled = InstalledModels.IsEnabled = modelEnabled;
        GetKeyButton.IsEnabled = ApiKey.IsEnabled = ModelName.IsEnabled = modelEnabled;
        InstalledModels.Visibility = InstalledModels.HasItems ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Visibility = localAvailable ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.Visibility = recommendation is not null ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Content = FindOllamaApp() is null ? L("Установить Ollama", "Install Ollama") : L("Запустить Ollama", "Start Ollama");
        SaveModelButton.Content = SelectedProvider switch
        {
            ModelKind.Ollama => L("Подключить модель", "Connect model"),
            ModelKind.OpenAI or ModelKind.Gemini => L("Проверить и подключить", "Test and connect"),
            _ => L("Оставить таймеры и напоминания", "Use timers and reminders")
        };
        SaveModelButton.IsEnabled = !Busy && (SelectedProvider == ModelKind.None ||
            (modelEnabled && (!local || InstalledModels.SelectedItem is LocalModel)));
        CancelWorkButton.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
        SaveKeysButton.IsEnabled = ConnectButton.IsEnabled = !Busy;
        RefreshGoogle();
        if (models.IsPaused && SelectedProvider != ModelKind.None)
            ModelStatus.Text = L("Помощник на паузе. Возобнови его через меню в трее.", "The assistant is paused. Resume it from the tray menu.");
    }

    private void UpdateModelAction(object sender, SelectionChangedEventArgs e)
    {
        if (ready)
            RefreshControls();
    }

    private async void FindLocal(object sender, RoutedEventArgs e) => await PerformAsync(DiscoverLocalAsync, ModelStatus);

    private async Task DiscoverLocalAsync(CancellationToken cancellation)
    {
        var installed = await models.Local.FindAsync(cancellation);
        localAvailable = installed is not null;
        recommendation = null;
        var suitable = new List<LocalModel>();
        if (installed is null)
        {
            InstalledModels.ItemsSource = suitable;
            ModelStatus.Text = L("Ollama пока недоступна на этом компьютере.", "Ollama is not available on this PC yet.");
            return;
        }

        ModelStatus.Text = L("Проверяю установленные модели…", "Checking installed models…");
        foreach (var model in installed.Where(models.Local.Fits).OrderBy(model => model.Bytes))
            if (await models.Local.SupportsToolsAsync(model.Name, cancellation))
                suitable.Add(model);

        string preferred = store.ReadSetting("model", new ModelOptions(), secret: true).Model;
        InstalledModels.ItemsSource = suitable;
        InstalledModels.SelectedItem = OllamaLocal.FindModel(suitable, preferred) ?? suitable.FirstOrDefault();
        if (suitable.Count > 0)
        {
            ModelStatus.Text = L("Подходящая модель найдена. Нажми «Подключить модель» для проверки.",
                "Found a suitable model. Select Connect model to test it.");
            return;
        }

        var suggested = models.Local.Recommendation;
        if (!models.Local.Fits(suggested))
        {
            ModelStatus.Text = L("Сейчас мало свободной памяти. Закрой тяжёлые программы и нажми «Проверить Ollama».",
                "Free memory is low. Close demanding apps and select Check Ollama.");
            return;
        }
        if (OllamaLocal.FindModel(installed, suggested.Name) is not null)
        {
            ModelStatus.Text = L("Ollama видит рекомендуемую модель, но она недоступна для действий. Обнови Ollama и повтори проверку.",
                "Ollama sees the recommended model, but it does not support actions. Update Ollama and check again.");
            return;
        }

        recommendation = suggested;
        string size = (suggested.Bytes / 1e9).ToString("0.0");
        DownloadButton.Content = L($"Скачать модель · ≈ {size} ГБ", $"Download model · ≈ {size} GB");
        ModelStatus.Text = L($"Рекомендую {suggested.Name}. Модель сохранится на этом ПК.",
            $"Recommended: {suggested.Name}. The model will be stored on this PC.");
    }

    private static string? FindOllamaApp()
    {
        string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama app.exe");
        return File.Exists(app) ? app : null;
    }

    private static void OpenExternal(string address)
    {
        using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    }

    private async void InstallOllama(object sender, RoutedEventArgs e) => await PerformAsync(async cancellation =>
    {
        string? executable = FindOllamaApp();
        OpenExternal(executable ?? "https://ollama.com/download/windows");
        ModelStatus.Text = executable is null
            ? L("Открыл страницу Ollama. Скачай установщик для Windows и запусти его. Здесь автоматически продолжится поиск модели.",
                "Ollama's download page is open. Run its Windows installer. Model discovery will continue here automatically.")
            : L("Запускаю Ollama и жду ответа…", "Starting Ollama and waiting for it to respond…");
        ModelProgress.IsIndeterminate = true;
        ModelProgress.Visibility = Visibility.Visible;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            while (await models.Local.FindAsync(deadline.Token) is null)
                await Task.Delay(TimeSpan.FromSeconds(2), deadline.Token);
            await DiscoverLocalAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            ModelStatus.Text = L("Когда установка закончится, нажми «Проверить Ollama».", "When installation finishes, select Check Ollama.");
        }
    }, ModelStatus);

    private async void DownloadModel(object sender, RoutedEventArgs e)
    {
        if (recommendation is not { } model)
            return;

        await PerformAsync(async cancellation =>
        {
            ModelProgress.IsIndeterminate = true;
            ModelProgress.Visibility = Visibility.Visible;
            var progress = new Progress<ModelDownloadProgress>(update =>
            {
                if (closed || cancellation.IsCancellationRequested)
                    return;
                bool transferring = update.Stage.StartsWith("pulling ", StringComparison.Ordinal) && update.Total > 0;
                ModelProgress.IsIndeterminate = !transferring;
                if (transferring)
                    ModelProgress.Value = Math.Clamp(100d * update.Completed / update.Total, 0, 100);
                ModelStatus.Text = transferring
                    ? L($"Загружаю модель · {ModelProgress.Value:0}%", $"Downloading model · {ModelProgress.Value:0}%")
                    : L("Готовлю или проверяю файлы модели…", "Preparing or verifying model files…");
            });
            await models.DownloadLocalAsync(model, progress, cancellation);
            await DiscoverLocalAsync(cancellation);
            ModelStatus.Text = L("Проверяю, что котик может выполнять действия…", "Checking that your pet can perform actions…");
            ModelProgress.IsIndeterminate = true;
            await ConnectModelAsync(new(ModelKind.Ollama, model.Name), cancellation);
            ModelStatus.Text = L("Модель скачана, проверена и подключена.", "Model downloaded, tested and connected.");
        }, ModelStatus);
    }

    private void GetApiKey(object sender, RoutedEventArgs e)
    {
        try
        {
            OpenExternal(SelectedProvider == ModelKind.Gemini ? "https://aistudio.google.com/apikey" :
                "https://platform.openai.com/api-keys");
        }
        catch (Exception error) { ModelStatus.Text = error.Message; }
    }

    private async void SaveModel(object sender, RoutedEventArgs e)
    {
        var kind = SelectedProvider;
        var options = kind switch
        {
            ModelKind.Ollama when InstalledModels.SelectedItem is LocalModel model => new ModelOptions(kind, model.Name),
            ModelKind.OpenAI or ModelKind.Gemini => new ModelOptions(kind,
                string.IsNullOrWhiteSpace(ModelName.Text) ? DefaultCloudModel(kind) : ModelName.Text.Trim(), ApiKey.Password.Trim()),
            _ => new ModelOptions()
        };
        if (kind == ModelKind.Ollama && options.Kind == ModelKind.None)
            return;
        if (AssistantModels.CloudName(kind) is { } provider && options.Key.Length == 0)
        {
            ModelStatus.Text = L($"Получи и вставь API-ключ {provider}.", $"Get and paste a {provider} API key.");
            ApiKey.Focus();
            return;
        }
        await PerformAsync(cancellation => ConnectModelAsync(options, cancellation), ModelStatus);
    }

    private async Task ConnectModelAsync(ModelOptions options, CancellationToken cancellation)
    {
        await models.CheckAsync(options, cancellation);
        cancellation.ThrowIfCancellationRequested();
        var previous = store.ReadSetting("model", new ModelOptions(), secret: true);
        if (previous.Kind != options.Kind && AssistantModels.CloudName(previous.Kind) is not null)
            store.WriteSetting($"model-{previous.Kind}", previous, secret: true);
        store.WriteSetting("model", options, secret: true);
        ModelStatus.Text = options.Kind == ModelKind.None ? L("Таймеры и напоминания включены.", "Timers and reminders are enabled.")
            : L($"Подключено · {options.Model}", $"Connected · {options.Model}");
    }

    private async void ConnectGoogle(object sender, RoutedEventArgs e)
    {
        if (File.Exists(bundledOAuth))
        {
            await PerformAsync(cancellation => google.ConnectAsync(bundledOAuth, cancellation));
            return;
        }
        var picker = new OpenFileDialog { Filter = "Google OAuth JSON|*.json" };
        if (!Busy && picker.ShowDialog(this) == true)
            await PerformAsync(cancellation => google.ConnectAsync(picker.FileName, cancellation));
    }

    private async void DisconnectGoogle(object sender, RoutedEventArgs e) =>
        await PerformAsync(google.DisconnectAsync);

    private async void SaveKeys(object sender, RoutedEventArgs e)
    {
        var options = new InputOptions(ChatKey.Text.Trim(), VoiceKey.Text.Trim(), VoiceEnabled.IsChecked == true);
        await PerformAsync(async cancellation =>
        {
            if (options.Dictation)
            {
                Status.Text = L("Загружаю модель диктовки…", "Downloading the dictation model…");
                await voice.PrepareAsync(cancellation);
            }
            cancellation.ThrowIfCancellationRequested();
            hotkeys.Configure(options.Chat, options.Dictation ? options.Voice : null);
            store.WriteSetting("input", options);
        });
    }

    internal void CancelOperation() => operation?.Cancel();

    private void CancelWork(object sender, RoutedEventArgs e) => CancelOperation();

    private async Task PerformAsync(Func<CancellationToken, Task> work, TextBlock? target = null)
    {
        if (Busy || closed)
            return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        RefreshControls();
        var status = target ?? Status;
        status.Text = L("Проверяю…", "Checking…");
        try
        {
            await work(cancellation.Token);
            if (target is null && !closed)
                status.Text = L("Сохранено.", "Saved.");
        }
        catch (OperationCanceledException) when (!closed) { status.Text = L("Операция отменена или истекло время ожидания.", "Cancelled or timed out."); }
        catch (Exception error) { if (!closed) status.Text = error.Message; }
        finally
        {
            operation = null;
            if (!closed)
            {
                ModelProgress.Visibility = Visibility.Collapsed;
                RefreshControls();
            }
        }
    }
}
