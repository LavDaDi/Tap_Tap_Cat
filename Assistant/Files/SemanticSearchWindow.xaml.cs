using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using Microsoft.Win32;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

public partial class SemanticSearchWindow : Window
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = TimeSpan.FromMinutes(2) };
    private readonly AssistantSemanticSearch search;
    private string? folder;
    private CancellationTokenSource? active;
    private bool closed;

    internal SemanticSearchWindow(string? initialFolder = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopTheme.ApplyCaption(this);
        search = new(http);
        Title = Heading.Text = L("Поиск по смыслу", "Semantic search");
        QueryLabel.Text = L("Что нужно найти?", "What are you looking for?");
        ChooseFolder.Content = L("Выбрать папку…", "Choose folder…");
        SearchButton.Content = L("Найти", "Search");
        CancelButton.Content = L("Остановить", "Stop");
        AutomationProperties.SetName(FolderField, L("Папка поиска", "Search folder"));
        AutomationProperties.SetName(Results, L("Результаты поиска", "Search results"));
        SetFolder(Directory.Exists(initialFolder) ? initialFolder : null);
        Status.Text = L("Поиск проходит на компьютере. Нужен запущенный Ollama с моделью bge-m3.",
            "Search runs on this computer. It requires Ollama running with the bge-m3 model.");
        Loaded += (_, _) => (folder is null ? (IInputElement)ChooseFolder : Query).Focus();
        Closed += (_, _) =>
        {
            closed = true;
            active?.Cancel();
            http.Dispose();
        };
    }

    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = L("Выбери папку для поиска", "Choose a folder to search") };
        if (folder is not null)
            picker.InitialDirectory = folder;
        if (picker.ShowDialog(this) != true)
            return;
        SetFolder(picker.FolderName);
        Results.ItemsSource = null;
        Status.Text = "";
        Query.Focus();
    }

    private void SetFolder(string? path)
    {
        folder = path;
        FolderField.Text = path ?? L("Папка не выбрана", "No folder selected");
        SearchButton.IsEnabled = path is not null;
    }

    private async void Start(object sender, RoutedEventArgs e) => await RunAsync();

    private async void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await RunAsync();
    }

    private async Task RunAsync()
    {
        if (active is not null || folder is not { } root)
            return;
        string query = Query.Text.Trim();
        if (query.Length == 0)
        {
            Status.Text = L("Напиши, какой документ ищешь.", "Describe the document you are looking for.");
            Query.Focus();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        SearchButton.IsEnabled = ChooseFolder.IsEnabled = Query.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        Results.ItemsSource = null;
        Status.Text = L("Подключаюсь к локальной модели…", "Connecting to the local model…");
        try
        {
            var progress = new Progress<int>(count =>
            {
                if (!closed && ReferenceEquals(active, cancellation))
                    Status.Text = L($"Ищу по содержимому. Просмотрено файлов: {count}.",
                        $"Searching contents. Files scanned: {count}.");
            });
            var result = await Task.Run(() => search.SearchAsync(root, query, cancellation.Token, progress), cancellation.Token);
            if (closed)
                return;
            Results.ItemsSource = result.Hits.Select(hit => new Row(hit.FilePath, Path.GetFileName(hit.FilePath),
                Path.GetRelativePath(root, hit.FilePath), hit.Location, hit.Quote)).ToArray();
            Status.Text = result.Hits.Length == 0
                ? L("В папке не нашлось документов с доступным текстом.", "No documents with readable text were found in this folder.")
                : L($"Наиболее близкие результаты · просмотрено файлов: {result.ScannedFiles}.",
                    $"Closest matches · files scanned: {result.ScannedFiles}.");
            if (result.SkippedFiles > 0)
                Status.Text += L($" Пропущено: {result.SkippedFiles}.", $" Skipped: {result.SkippedFiles}.");
            if (result.Limited)
                Status.Text += L(" Просмотрена только часть папки или длинных документов.",
                    " Only part of the folder or long documents were scanned.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!closed)
                Status.Text = L("Поиск остановлен.", "Search stopped.");
        }
        catch (HttpRequestException error) when (!closed)
        {
            Status.Text = error.StatusCode is null
                ? L("Не удалось подключиться к локальному Ollama. Запусти его и повтори.",
                    "Could not connect to local Ollama. Start Ollama and try again.")
                : L($"Ollama завершил запрос с ошибкой ({(int)error.StatusCode.Value}).",
                    $"Ollama returned an error ({(int)error.StatusCode.Value}).");
        }
        catch (OperationCanceledException) when (!closed)
        {
            Status.Text = L("Локальная модель не ответила вовремя.", "The local model did not respond in time.");
        }
        catch (Exception error)
        {
            if (!closed)
                Status.Text = error.Message;
        }
        finally
        {
            active = null;
            if (!closed)
            {
                SearchButton.IsEnabled = ChooseFolder.IsEnabled = Query.IsEnabled = true;
                CancelButton.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void Stop(object sender, RoutedEventArgs e) => active?.Cancel();

    private void OpenHit(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row })
            return;
        try
        {
            EditableFile.RejectReparsePoints(row.FilePath);
            Process.Start(new ProcessStartInfo(row.FilePath) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error)
        {
            Status.Text = error.Message;
        }
    }

    private sealed record Row(string FilePath, string FileName, string RelativePath, string Location, string Quote)
    {
        public string OpenLabel => L("Открыть", "Open");
    }
}
