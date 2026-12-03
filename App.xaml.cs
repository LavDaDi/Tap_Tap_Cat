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
            cat = new CatWindow();
            MainWindow = cat;
            desktop = new DesktopPresence(cat, startingWindow);
            cat.Show();
            desktop.PlaceCat();

            var assets = typeof(App).Assembly;
            using (var iconStream = assets.GetManifestResourceStream("Cat.ico")!)
            using (var embeddedIcon = new Icon(iconStream))
                icon = (Icon)embeddedIcon.Clone();
            meow = new SoundPlayer(assets.GetManifestResourceStream("Meow.wav")!);
            meow.Load();

            menu = new Forms.ContextMenuStrip();
            var show = new Forms.ToolStripMenuItem("Скрыть котика");
            show.Click += (_, _) =>
            {
                if (cat.IsVisible)
                    cat.Hide();
                else
                {
                    desktop.PlaceCat();
                    cat.Show();
                }
                show.Text = cat.IsVisible ? "Скрыть котика" : "Показать котика";
            };
            var mute = new Forms.ToolStripMenuItem("Мяуканье") { CheckOnClick = true, Checked = true };
            mute.CheckedChanged += (_, _) =>
            {
                if (mute.Checked)
                    ScheduleMeow();
                else
                {
                    meowTimer!.Stop();
                    meow.Stop();
                }
            };
            menu.Items.Add(show);
            menu.Items.Add(mute);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Выйти", null, (_, _) => Shutdown());
            tray = new Forms.NotifyIcon { Icon = icon, Text = "Tap Tap Cat", ContextMenuStrip = menu, Visible = true };

            meowTimer = new DispatcherTimer();
            meowTimer.Tick += (_, _) =>
            {
                if (cat.IsVisible && cat.IsExpanded && Native.WasRecentlyActive(TimeSpan.FromMinutes(2)))
                {
                    cat.Mew();
                    meow.Play();
                }
                ScheduleMeow();
            };
            ScheduleMeow();
        }
        catch (Exception error)
        {
            MessageBox.Show($"Не удалось запустить Tap Tap Cat.\n\n{error.Message}", "Tap Tap Cat",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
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
