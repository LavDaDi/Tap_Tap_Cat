using System.Windows;
using System.Windows.Interop;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

public partial class FocusNotice : Window
{
    internal nint Handle { get; }

    internal FocusNotice(PetSettings appearance, string? message = null)
    {
        InitializeComponent();
        Avatar.ApplyAppearance(appearance with { Edge = ScreenEdge.Right });
        PetName.Text = appearance.DisplayName;
        Kind.Text = message is null ? L("Фокус", "Focus") : L("Напоминание", "Reminder");
        Message.Text = message ?? L("Время фокуса вышло", "Focus session complete");
        Handle = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeNonActivating(Handle, clickThrough: true);
    }
}
