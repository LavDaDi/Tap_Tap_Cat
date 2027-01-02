using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TapTapCat;

internal static class DesktopTheme
{
    internal static bool IsDark { get; private set; } = true;

    private static readonly (string Key, uint Light, uint Dark)[] Colors =
    [
        ("Paper", 0xF7F9FA, 0x131820), ("Surface", 0xFFFFFF, 0x1C2530),
        ("Ink", 0x18272C, 0xF0F3F7), ("Muted", 0x54636D, 0xA8B5C5),
        ("Line", 0xD1DCDF, 0x303A48), ("Plum", 0x17634B, 0xA5E8CC),
        ("AccentInk", 0xFFFFFF, 0x13251E), ("Tint", 0xDBEFE6, 0x233B34),
        ("Shelf", 0xEEF3F4, 0x10141B), ("ReviewSurface", 0xF2F6F6, 0x171D26),
        ("AssistantAvatar", 0xE3EAF1, 0x273343), ("AssistantRule", 0xE0E7E8, 0x242D38),
        ("AssistantMenu", 0xFFFFFF, 0x202936), ("AssistantMenuHover", 0xE8F0EF, 0x2A3744),
        ("Warning", 0xFFF2D7, 0x382D23), ("WarningInk", 0x79501C, 0xF1C987),
        ("DiffAdded", 0xE8F6EE, 0x233B34),
        ("DiffRemoved", 0xFAECEF, 0x422C37), ("DiffAddedInk", 0x17634B, 0xA4E5BE),
        ("DiffRemovedInk", 0x98394A, 0xFFADB9)
    ];

    internal static void Apply(bool dark)
    {
        IsDark = dark;
        if (Application.Current is not { } app)
            return;
        foreach (var (key, light, night) in Colors)
        {
            uint value = dark ? night : light;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value));
            brush.Freeze();
            app.Resources[key] = brush;
        }
    }

    internal static System.Drawing.Color DrawingColor(string key)
    {
        foreach (var color in Colors)
            if (color.Key == key)
                return System.Drawing.Color.FromArgb(unchecked((int)(0xFF000000 | (IsDark ? color.Dark : color.Light))));
        throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown desktop theme color.");
    }

    internal static void ApplyCaption(Window window) => ApplyCaption(window, IsDark);

    internal static void ApplyCaption(Window window, bool dark)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
            return;
        int useDark = dark && !SystemParameters.HighContrast ? 1 : 0;
        const int useImmersiveDarkMode = 20;
        _ = DwmSetWindowAttribute(handle, useImmersiveDarkMode, ref useDark, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
