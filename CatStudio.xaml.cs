using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TapTapCat;

public partial class CatStudio : Window
{
    internal sealed record ProgramChoice(string Key, StudioTarget[] Saved);

    private readonly Action<string> notify;
    private readonly string file;
    private readonly Func<List<StudioTarget>> listWindows;
    private readonly List<SavedDesk> desks;
    private readonly HashSet<string> openedLinks = new(StringComparer.OrdinalIgnoreCase);
    private SavedDesk? editing;

    internal CatStudio(Action<string> notify, string? file = null, Func<List<StudioTarget>>? listWindows = null)
    {
        InitializeComponent();
        this.notify = notify;
        this.file = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TapTapCat", "workplaces.json");
        this.listWindows = listWindows ?? StudioDesktop.Windows;
        SourceInitialized += (_, _) => DesktopTheme.ApplyCaption(this, dark: true);
        desks = File.Exists(this.file) ? JsonSerializer.Deserialize<List<SavedDesk>>(File.ReadAllText(this.file)) ?? [] : [];
        ReloadDesks(desks.LastOrDefault());
    }

    private static string AppName(StudioTarget window) =>
        string.IsNullOrWhiteSpace(window.DisplayName) ? window.App : window.DisplayName;

    private void ReloadDesks(SavedDesk? selection)
    {
        Desks.ItemsSource = null;
        Desks.ItemsSource = desks;
        Desks.SelectedItem = selection;
        ShowDetails();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditorPane.Visibility != Visibility.Visible)
        {
            Status.Text = "";
            ShowDetails();
        }
    }

    private void ShowDetails()
    {
        editing = null;
        EditorPane.Visibility = Visibility.Collapsed;
        Desks.IsEnabled = NewButton.IsEnabled = true;
        SetDeletePrompt(false);
        var desk = Desks.SelectedItem as SavedDesk;
        EmptyPane.Visibility = desk is null ? Visibility.Visible : Visibility.Collapsed;
        DetailsPane.Visibility = desk is null ? Visibility.Collapsed : Visibility.Visible;
        if (desk is null) return;

        var apps = desk.Windows.GroupBy(w => w.AppKey, StringComparer.OrdinalIgnoreCase).ToArray();
        DetailName.Text = desk.Name;
        DetailCounts.Text = $"Программ: {apps.Length}   ·   Окон: {desk.Windows.Length}   ·   Ссылок: {desk.Links.Length}";
        DetailNote.Text = desk.Note;
        NoteCard.Visibility = string.IsNullOrWhiteSpace(desk.Note) ? Visibility.Collapsed : Visibility.Visible;
        DetailPrograms.Text = string.Join("\n", apps.Select(app => $"{AppName(app.First())}  ·  окон: {app.Count()}"));
        ProgramsSummary.Visibility = apps.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DetailLinks.Text = string.Join("\n", desk.Links);
        LinksSummary.Visibility = desk.Links.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NewClick(object sender, RoutedEventArgs e) => OpenEditor(null);

    private void EditClick(object sender, RoutedEventArgs e)
    {
        if (Desks.SelectedItem is SavedDesk desk) OpenEditor(desk);
    }

    private void OpenEditor(SavedDesk? desk)
    {
        try
        {
            PopulatePrograms(desk?.Windows ?? [], listWindows());
        }
        catch (Exception error)
        {
            Status.Text = error.Message;
            return;
        }
        editing = desk;
        EditorHeading.Text = desk is null ? "Новое рабочее место" : "Редактирование";
        SaveButton.Content = desk is null ? "Сохранить место" : "Сохранить изменения";
        DeskName.Text = desk?.Name ?? "";
        Note.Text = desk?.Note ?? "";
        Links.Text = string.Join(Environment.NewLine, desk?.Links ?? []);
        Status.Text = "";
        Desks.IsEnabled = NewButton.IsEnabled = false;
        DetailsPane.Visibility = EmptyPane.Visibility = Visibility.Collapsed;
        EditorPane.Visibility = Visibility.Visible;
        DeskName.Focus();
        DeskName.SelectAll();
    }

    private void PopulatePrograms(StudioTarget[] saved, List<StudioTarget> live)
    {
        Choices.Children.Clear();
        var active = live.GroupBy(w => w.AppKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        var groups = saved.GroupBy(w => w.AppKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, windows) in active)
        {
            if (groups.ContainsKey(key)) continue;
            var sample = windows[0];
            if (sample.Executable is not null && groups.TryGetValue(sample.App, out var older) && older.All(w => w.Executable is null))
            {
                groups.Remove(sample.App);
                groups[key] = older;
            }
        }
        var programs = groups.Keys.Union(active.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(key => (Key: key, Saved: groups.GetValueOrDefault(key), Open: active.GetValueOrDefault(key)))
            .OrderBy(app => AppName((app.Open ?? app.Saved!)[0]), StringComparer.CurrentCultureIgnoreCase);
        foreach (var app in programs)
        {
            var windows = app.Saved ?? app.Open!;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = AppName((app.Open ?? windows)[0]), VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock
            {
                Text = app.Open is null ? $"Окон: {windows.Length} · закрыта" : $"Окон: {windows.Length}",
                Foreground = (Brush)FindResource("MutedBrush"),
                Margin = new Thickness(12, 0, 0, 0)
            });
            Choices.Children.Add(new CheckBox
            {
                Content = label,
                Tag = new ProgramChoice(app.Key, app.Saved ?? []),
                IsChecked = app.Saved is not null,
                ToolTip = string.Join("\n", windows.Select(window => window.Title))
            });
        }
        NoPrograms.Visibility = Choices.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelEditClick(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        ShowDetails();
        if (EditButton.IsVisible) EditButton.Focus();
        else NewButton.Focus();
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        string name = DeskName.Text.Trim();
        var apps = Choices.Children.OfType<CheckBox>().Where(c => c.IsChecked == true)
            .Select(c => (ProgramChoice)c.Tag).ToArray();
        var links = Links.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (name.Length == 0 || desks.Any(d => !ReferenceEquals(d, editing) && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
            apps.Length + links.Length == 0)
        {
            Status.Text = "Введи уникальное название и выбери программы или ссылки.";
            return;
        }
        if (links.Any(l => !Uri.TryCreate(l, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            Status.Text = "Проверь адреса ссылок. Поддерживаются http и https.";
            return;
        }
        try
        {
            var remaining = apps.Where(app => app.Saved.Length == 0).Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var retained = apps.SelectMany(app => app.Saved);
            var added = remaining.Count == 0 ? [] : listWindows().Where(w => remaining.Contains(w.AppKey)).ToArray();
            if (remaining.Except(added.Select(w => w.AppKey), StringComparer.OrdinalIgnoreCase).Any())
            {
                Status.Text = "У одной из выбранных программ больше нет открытых окон. Открой её или сними флажок.";
                return;
            }
            var desk = new SavedDesk(name, Note.Text.Trim(), links, [.. retained, .. added]);
            var updated = desks.ToList();
            bool isNew = editing is null;
            if (isNew) updated.Add(desk);
            else updated[desks.IndexOf(editing!)] = desk;
            Persist(updated);
            ReloadDesks(desk);
            Status.Text = isNew ? "Рабочее место сохранено." : "Изменения сохранены.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void Persist(List<SavedDesk> updated)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tempFile = file + ".tmp";
        File.WriteAllText(tempFile, JsonSerializer.Serialize(updated));
        File.Move(tempFile, file, overwrite: true);
        desks.Clear();
        desks.AddRange(updated);
    }

    private void SetDeletePrompt(bool show)
    {
        DetailActions.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        DeletePrompt.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AskDeleteClick(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        SetDeletePrompt(true);
        CancelDeleteButton.Focus();
    }

    private void CancelDeleteClick(object sender, RoutedEventArgs e)
    {
        SetDeletePrompt(false);
        DeleteButton.Focus();
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (Desks.SelectedItem is not SavedDesk desk) return;
        try
        {
            int index = desks.IndexOf(desk);
            var updated = desks.ToList();
            updated.RemoveAt(index);
            Persist(updated);
            ReloadDesks(desks.ElementAtOrDefault(Math.Min(index, desks.Count - 1)));
            Status.Text = "Рабочее место удалено.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (Desks.SelectedItem is not SavedDesk desk) return;
        Desks.IsEnabled = NewButton.IsEnabled = DetailActions.IsEnabled = false;
        Status.Text = "Восстанавливаю рабочее место…";
        try
        {
            Status.Text = await StudioDesktop.Restore(desk);
            foreach (var url in desk.Links.Where(u => !openedLinks.Contains(u) && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"))
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                openedLinks.Add(url);
            }
            if (desk.Note.Length > 0) notify(desk.Note);
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally { Desks.IsEnabled = NewButton.IsEnabled = DetailActions.IsEnabled = true; }
    }
}
