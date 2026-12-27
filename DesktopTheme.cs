using System.Windows;
using System.Windows.Media;

namespace TapTapCat;

internal static class DesktopTheme
{
    private static readonly (string Key, uint Light, uint Dark)[] Colors =
    [
        ("Paper", 0xFCFCFB, 0x191E28), ("Surface", 0xFFFFFF, 0x242D3D),
        ("Ink", 0x1B263B, 0xEDF2FF), ("Muted", 0x52627B, 0xAFBDD3),
        ("Line", 0xDCE3EE, 0x364258), ("Plum", 0x325BD0, 0xA3B8FF),
        ("AccentInk", 0xFFFFFF, 0x172747), ("Tint", 0xE7EEFF, 0x293A60),
        ("Shelf", 0xEFF2F7, 0x131822), ("ReviewSurface", 0xF6F8FC, 0x1D2534),
        ("Warning", 0xFFF2D7, 0x403525), ("DiffAdded", 0xE8F6EE, 0x233B34),
        ("DiffRemoved", 0xFAECEF, 0x422C37), ("DiffAddedInk", 0x17634B, 0xA4E5BE),
        ("DiffRemovedInk", 0x98394A, 0xFFADB9)
    ];

    internal static void Apply(bool dark)
    {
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
}
