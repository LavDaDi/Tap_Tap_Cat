using System;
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
    private SoundPlayer? meow;
    private DispatcherTimer? meowTimer;
    private DispatcherTimer? focusTimer;
    private readonly SettingsStore settingsStore = SettingsStore.ForCurrentUser();
    private PetSettings settings = new();
    private SettingsWindow? settingsWindow;
    private readonly FocusSession focus = new(TimeProvider.System);
    private FocusNotice? notice;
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
                assistant = new AssistantHost(cat, ShowReminder, settings.DisplayName);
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

    private Forms.ContextMenuStrip CreateTrayMenu()
    {
        var trayMenu = new Forms.ContextMenuStrip();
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
        });
        var quietMode = new Forms.ToolStripMenuItem("Тихий режим") { CheckOnClick = true };
        quietMode.CheckedChanged += (_, _) =>
        {
            quiet = quietMode.Checked;
            if (quiet)
                meow!.Stop();
        };

        var focusMenu = new Forms.ToolStripMenuItem("Фокус");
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
        trayMenu.Opening += (_, _) =>
        {
            show.Text = cat!.IsVisible ? "Скрыть питомца" : "Показать питомца";
            counter.Text = $"Ударов за запуск: {desktop!.TapCount:N0}";
            RefreshFocusMenu();
        };
        focusMenu.DropDownOpening += (_, _) => RefreshFocusMenu();
        focusTimer.Tick += (_, _) =>
        {
            if (trayMenu.Visible)
                RefreshFocusMenu();
        };
        trayMenu.Items.AddRange([new Forms.ToolStripMenuItem(AssistantWindow.L("Открыть помощника", "Open assistant"), null, (_, _) =>
            {
                if (assistant is not null)
                    assistant.Open();
                else
                    MessageBox.Show(AssistantWindow.L("Хранилище помощника недоступно.", "The assistant database is unavailable."), "Tap Tap Cat");
            }), show, new Forms.ToolStripMenuItem("Настройки", null, (_, _) => OpenSettings()),
            quietMode, focusMenu, counter, new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Выйти", null, (_, _) => Shutdown())]);
        return trayMenu;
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
        assistant?.SetPetName(value.DisplayName);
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
        if (focus.Status != FocusStatus.Running && notice is null)
            focusTimer!.Stop();
    }

    private void ShowReminder(string text)
    {
        if (cat!.IsVisible && notice is null)
        {
            ShowNotice(text.Length > 250 ? text[..247] + "…" : text);
            focusTimer!.Start();
        }
        else
            tray!.ShowBalloonTip(8000, "Tap Tap Cat", text, Forms.ToolTipIcon.Info);
    }

    private void ShowNotice(string? message = null)
    {
        if (!cat!.IsVisible)
            return;

        DismissNotice();
        notice = new FocusNotice(message);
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
