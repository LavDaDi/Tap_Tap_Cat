using System;
using System.Collections.Generic;
using System.Drawing;
using System.Media;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace TapTapCat;

public partial class App : Application
{
    private Mutex? instance;
    private CatWindow? cat;
    private DesktopPresence? desktop;
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? menu;
    private Icon? icon;
    private Font? trayFont;
    private Font? trayHeadingFont;
    private SoundPlayer? meow;
    private DispatcherTimer? meowTimer;
    private DispatcherTimer? focusTimer;
    private readonly SettingsStore settingsStore = SettingsStore.ForCurrentUser();
    private PetSettings settings = new();
    private SettingsWindow? settingsWindow;
    private readonly FocusSession focus = new(TimeProvider.System);
    private FocusNotice? notice;
    private readonly Queue<(string? Message, Action? OpenChat)> pendingNotices = new();
    private long noticeShown;
    private bool quiet;
    private AssistantHost? assistant;

    private bool CanPlayMeow => settings.MeowSound && !quiet && focus.Status != FocusStatus.Running;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(false, @"Local\TapTapCat", out bool firstInstance);
        if (!firstInstance)
        {
            Shutdown();
            return;
        }

        try
        {
            var startingWindow = Native.GetForegroundWindow();
            settings = settingsStore.Load();
            cat = new CatWindow();
            MainWindow = cat;
            cat.ApplyAppearance(settings);
            desktop = new DesktopPresence(cat, startingWindow, settings);
            cat.Show();
            desktop.PlaceCat();

            var assets = typeof(App).Assembly;
            using (var iconStream = assets.GetManifestResourceStream("Cat.ico")!)
            using (var embeddedIcon = new Icon(iconStream))
                icon = (Icon)embeddedIcon.Clone();
            meow = new SoundPlayer(assets.GetManifestResourceStream("Meow.wav")!);
            meow.Load();

            menu = CreateTrayMenu();
            tray = new Forms.NotifyIcon { Icon = icon, Text = TrayTitle, ContextMenuStrip = menu, Visible = true };
            try
            {
                assistant = new AssistantHost(cat, ShowReminder, ShowTaskCompletion, desktop.PlaceChat, settings, OpenSettings);
                assistant.RestoreUnreadCompletions();
            }
            catch (Exception error)
            {
                tray.ShowBalloonTip(6000, "Tap Tap Cat", $"Помощник недоступен: {error.Message}", Forms.ToolTipIcon.Warning);
            }

            meowTimer = new DispatcherTimer();
            meowTimer.Tick += (_, _) => PlayScheduledMeow();
            ScheduleMeow();
        }
        catch (Exception error)
        {
            MessageBox.Show($"Не удалось запустить Tap Tap Cat.\n\n{error.Message}", "Tap Tap Cat",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private CatStudio? studio;
    private void OpenWorkplaces()
    {
        try
        {
            if (studio == null)
            {
                studio = new CatStudio(ShowReminder);
                studio.Closed += (_, _) => studio = null;
            }
            studio.Show();
            studio.Activate();
        }
        catch (Exception error) { ShowReminder(error.Message); }
    }

    private Forms.ContextMenuStrip CreateTrayMenu()
    {
        trayFont = new Font("Segoe UI", 10);
        trayHeadingFont = new Font(trayFont, System.Drawing.FontStyle.Bold);
        var trayMenu = new Forms.ContextMenuStrip { Font = trayFont };
        (bool Dark, bool HighContrast)? renderedTheme = null;
        var heading = new Forms.ToolStripMenuItem { Name = "TrayHeading", Enabled = false, Font = trayHeadingFont };
        var show = new Forms.ToolStripMenuItem("Скрыть питомца", null, (_, _) =>
        {
            if (cat!.IsVisible)
            {
                cat.Hide();
                DismissNotice();
            }
            else
            {
                desktop!.PlaceCat();
                cat.Show();
                desktop.PlaceCat();
            }
        }) { Name = "PetVisibility" };
        var quietMode = new Forms.ToolStripMenuItem("Тихий режим") { CheckOnClick = true };
        quietMode.CheckedChanged += (_, _) =>
        {
            quiet = quietMode.Checked;
            if (quiet)
                meow!.Stop();
        };

        var focusMenu = new Forms.ToolStripMenuItem("Фокус") { Name = "Focus" };
        var focusStatus = new Forms.ToolStripMenuItem { Enabled = false };
        focusMenu.DropDownItems.Add(focusStatus);
        focusMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        var durations = new Forms.ToolStripMenuItem("Начать сессию");
        foreach (int minutes in new[] { 15, 25, 50 })
            durations.DropDownItems.Add($"{minutes} минут", null, (_, _) => StartFocus(minutes));
        focusMenu.DropDownItems.Add(durations);
        var pause = new Forms.ToolStripMenuItem("Пауза", null, (_, _) =>
        {
            if (focus.CompleteIfDue())
            {
                ShowNotice();
                UpdateFocus();
                return;
            }
            focus.Pause();
            UpdateFocus();
        });
        var resume = new Forms.ToolStripMenuItem("Продолжить", null, (_, _) =>
        {
            focus.Resume();
            meow!.Stop();
            focusTimer!.Start();
        });
        var cancel = new Forms.ToolStripMenuItem("Отменить сессию", null, (_, _) =>
        {
            focus.Cancel();
            UpdateFocus();
        });
        focusMenu.DropDownItems.AddRange([pause, resume, cancel]);

        focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        focusTimer.Tick += (_, _) => UpdateFocus();

        void RefreshFocusMenu()
        {
            var displayTime = TimeSpan.FromSeconds(Math.Ceiling(focus.Remaining.TotalSeconds)).ToString(@"mm\:ss");
            focusStatus.Text = focus.Status switch
            {
                FocusStatus.Running => $"Осталось {displayTime}",
                FocusStatus.Paused => $"Пауза · {displayTime}",
                FocusStatus.Completed => "Время фокуса вышло",
                _ => "Нет активной сессии"
            };
            focusMenu.Text = focus.Status switch
            {
                FocusStatus.Running => $"Фокус · {displayTime}",
                FocusStatus.Paused => $"Фокус на паузе · {displayTime}",
                FocusStatus.Completed => "Фокус · завершён",
                _ => "Фокус"
            };
            durations.Enabled = focus.Status is not (FocusStatus.Running or FocusStatus.Paused);
            pause.Visible = focus.Status == FocusStatus.Running;
            resume.Visible = focus.Status == FocusStatus.Paused;
            cancel.Visible = focus.Status is FocusStatus.Running or FocusStatus.Paused;
        }

        var counter = new Forms.ToolStripMenuItem { Enabled = false };
        var pauseAssistant = new Forms.ToolStripMenuItem { Enabled = false };
        pauseAssistant.Click += (_, _) =>
        {
            try { assistant?.TogglePause(); }
            catch (Exception error) { tray!.ShowBalloonTip(5000, "Tap Tap Cat", error.Message, Forms.ToolTipIcon.Warning); }
        };
        trayMenu.Opening += (_, _) =>
        {
            RefreshTrayRenderer();
            heading.Text = settings.DisplayName;
            show.Text = cat!.IsVisible ? "Скрыть питомца" : "Показать питомца";
            counter.Text = $"Ударов за запуск: {desktop!.TapCount:N0}";
            pauseAssistant.Enabled = assistant is not null;
            pauseAssistant.Text = assistant?.IsPaused == true
                ? AssistantWindow.L("Возобновить помощника", "Resume assistant")
                : AssistantWindow.L("Остановить помощника", "Stop assistant");
            RefreshFocusMenu();
        };
        focusMenu.DropDownOpening += (_, _) => RefreshFocusMenu();
        focusTimer.Tick += (_, _) =>
        {
            if (trayMenu.Visible)
                RefreshFocusMenu();
        };
        var fullChat = new Forms.ToolStripMenuItem(AssistantWindow.L("Открыть помощника", "Open assistant"),
            null, (_, _) => OpenAssistant(compact: false)) { Name = "Assistant" };
        var miniChat = new Forms.ToolStripMenuItem(AssistantWindow.L("Мини-чат", "Mini chat"),
            null, (_, _) => OpenAssistant(compact: true)) { Name = "MiniChat" };
        trayMenu.Items.AddRange([heading, counter, new Forms.ToolStripSeparator(), fullChat, miniChat,
            new Forms.ToolStripMenuItem("Рабочие места", null, (_, _) => OpenWorkplaces()) { Name = "Workplaces" },
            new Forms.ToolStripMenuItem("Настройки", null, (_, _) => OpenSettings()) { Name = "Settings" },
            new Forms.ToolStripSeparator(), show, quietMode, focusMenu, pauseAssistant, new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Выйти", null, (_, _) => Shutdown()) { Name = "Exit" }]);
        foreach (var item in trayMenu.Items)
            if (item is Forms.ToolStripMenuItem entry)
                entry.Padding = new Forms.Padding(3, 3, 10, 3);
        RefreshTrayRenderer();
        return trayMenu;

        void RefreshTrayRenderer()
        {
            var theme = (Dark: DesktopTheme.IsDark, HighContrast: SystemParameters.HighContrast);
            if (theme == renderedTheme) return;
            renderedTheme = theme;
            Forms.ToolStripRenderer renderer = theme.HighContrast ? new Forms.ToolStripSystemRenderer() : new PetTrayRenderer();
            trayMenu.Renderer = focusMenu.DropDown.Renderer = durations.DropDown.Renderer = renderer;
        }
    }

    private void OpenAssistant(bool compact)
    {
        if (assistant is null)
            MessageBox.Show(AssistantWindow.L("Хранилище помощника недоступно.", "The assistant database is unavailable."), "Tap Tap Cat");
        else if (compact)
            assistant.OpenCompact();
        else
            assistant.Open();
    }

    private void OpenSettings()
    {
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(settings, ApplySettings);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
            settingsWindow.Show();
        }
        if (settingsWindow.WindowState == WindowState.Minimized)
            settingsWindow.WindowState = WindowState.Normal;
        settingsWindow.Activate();
    }

    private void ApplySettings(PetSettings value)
    {
        settingsStore.Save(value);
        settings = value;
        cat!.ApplyAppearance(value);
        desktop!.ApplySettings(value);
        tray!.Text = TrayTitle;
        assistant?.SetAppearance(value);
        if (!CanPlayMeow)
            meow!.Stop();
        if (!value.MeowAnimation)
            cat.StopMeow();
    }

    private string TrayTitle => $"{settings.DisplayName} · Tap Tap Cat";

    private void StartFocus(int minutes)
    {
        DismissNotice();
        focus.Start(TimeSpan.FromMinutes(minutes));
        meow!.Stop();
        focusTimer!.Start();
    }

    private void UpdateFocus()
    {
        if (focus.CompleteIfDue())
            ShowNotice();

        if (notice is not null)
        {
            if (TimeProvider.System.GetElapsedTime(noticeShown) >= TimeSpan.FromSeconds(8))
                DismissNotice();
            else
                desktop!.PlaceNotice(notice.Handle);
        }
        if (notice is null && pendingNotices.TryDequeue(out var nextNotice))
            ShowNotice(nextNotice.Message, nextNotice.OpenChat);
        if (focus.Status != FocusStatus.Running && notice is null && pendingNotices.Count == 0)
            focusTimer!.Stop();
    }

    private void ShowReminder(string text)
    {
        ShowNotice(text.Length > 250 ? text[..247] + "…" : text);
        focusTimer!.Start();
    }

    private void ShowTaskCompletion(string title, Action openChat)
    {
        ShowNotice(title, openChat);
        if (notice is not null)
            focusTimer!.Start();
    }

    private void ShowNotice(string? message = null, Action? openChat = null)
    {
        if (message is null && !cat!.IsVisible)
            return;
        if (message is not null && assistant?.TryHandleOpenAssistantNotice(message, completion: openChat is not null) == true)
            return;

        if (notice is not null)
        {
            pendingNotices.Enqueue((message, openChat));
            return;
        }
        notice = new FocusNotice(settings, message, openChat is null ? null : () =>
        {
            DismissNotice();
            openChat();
        });
        desktop!.PlaceNotice(notice.Handle);
        notice.Show();
        desktop.PlaceNotice(notice.Handle);
        noticeShown = TimeProvider.System.GetTimestamp();
    }

    private void DismissNotice()
    {
        notice?.Close();
        notice = null;
    }

    private void PlayScheduledMeow()
    {
        desktop!.UpdateIdleState();
        if (cat!.CanMeow)
        {
            if (settings.MeowAnimation)
                cat.Mew();
            if (cat.IsExpanded && CanPlayMeow)
                meow!.Play();
        }
        ScheduleMeow();
    }

    private void ScheduleMeow()
    {
        meowTimer!.Stop();
        meowTimer.Interval = TimeSpan.FromSeconds(Random.Shared.Next(300, 601));
        meowTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        meowTimer?.Stop();
        focusTimer?.Stop();
        assistant?.Dispose();
        desktop?.Dispose();
        tray?.Dispose();
        menu?.Dispose();
        trayHeadingFont?.Dispose();
        trayFont?.Dispose();
        icon?.Dispose();
        if (meow is not null)
        {
            meow.Stop();
            meow.Stream?.Dispose();
            meow.Dispose();
        }
        instance?.Dispose();
        base.OnExit(e);
    }
}
