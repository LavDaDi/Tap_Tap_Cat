using System;
using System.Windows;
using System.Windows.Interop;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

public partial class FocusNotice : Window
{
    internal nint Handle { get; }
    private readonly Action? openChat;

    internal FocusNotice(PetSettings appearance, string? message = null, Action? openChat = null)
    {
        this.openChat = openChat;
        InitializeComponent();
        Avatar.ApplyAppearance(appearance with { Edge = ScreenEdge.Right });
        PetName.Text = appearance.DisplayName;
        Kind.Text = message is null ? L("Фокус", "Focus") : L("Напоминание", "Reminder");
        Message.Text = message ?? L("Время фокуса вышло", "Focus session complete");
        if (openChat is not null)
        {
            Kind.Text = L("Поручение выполнено", "Task completed");
            string label = L("Открыть чат", "Open chat");
            OpenChatButton.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(OpenChatButton, label);
            OpenChatButton.Visibility = Visibility.Visible;
        }
        Handle = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeNonActivating(Handle, clickThrough: openChat is null);
    }

    private void OpenChat(object sender, RoutedEventArgs e) => openChat?.Invoke();
}
