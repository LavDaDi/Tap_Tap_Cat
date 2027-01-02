using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

public partial class RemindersWindow : Window
{
    private readonly AssistantStore store;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? feedback;

    internal RemindersWindow(AssistantStore store, PetSettings appearance)
    {
        this.store = store;
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopTheme.ApplyCaption(this);
        Title = L("Напоминания и таймеры", "Reminders and timers");
        Heading.Text = Title;
        PetName.Text = appearance.DisplayName;
        Avatar.ApplyAppearance(appearance with { Edge = ScreenEdge.Right });
        CancelButton.Content = L("Отменить выбранное", "Cancel selected reminder");
        CloseButton.Content = L("Закрыть", "Close");
        refreshTimer.Tick += (_, _) => Refresh();
        Closed += (_, _) => refreshTimer.Stop();
        Refresh();
        refreshTimer.Start();
    }

    private void Refresh()
    {
        var reminders = store.ActiveReminders();
        if (ReminderList.ItemsSource is not System.Collections.Generic.IEnumerable<Reminder> current ||
            !current.SequenceEqual(reminders))
        {
            string? selectedId = (ReminderList.SelectedItem as Reminder)?.Id;
            ReminderList.ItemsSource = reminders;
            ReminderList.SelectedItem = reminders.Find(item => item.Id == selectedId);
        }
        CancelButton.IsEnabled = ReminderList.SelectedItem is Reminder;
        Status.Text = feedback ?? (reminders.Count == 0 ? L("Активных напоминаний нет.", "No active reminders.") : "");
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CancelButton.IsEnabled = ReminderList.SelectedItem is Reminder;

    private void CancelSelected(object sender, RoutedEventArgs e)
    {
        if (ReminderList.SelectedItem is not Reminder reminder)
            return;
        feedback = AssistantRunner.CancellationText(reminder, store.CancelReminder(reminder.Id));
        Refresh();
    }
}
