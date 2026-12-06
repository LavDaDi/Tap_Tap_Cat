using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace TapTapCat;

internal sealed class FocusNotice : Window
{
    internal nint Handle { get; }

    internal FocusNotice(string? message = null)
    {
        Title = "Tap Tap Cat";
        Width = 198;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 248, 236)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(80, 64, 73)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(13, 9, 13, 9),
            Child = new TextBlock
            {
                Text = message ?? "Время фокуса вышло",
                Foreground = new SolidColorBrush(Color.FromRgb(80, 64, 73)),
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            }
        };
        Handle = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeNonActivating(Handle, clickThrough: true);
    }
}
