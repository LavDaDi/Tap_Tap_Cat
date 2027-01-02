using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TapTapCat;

internal record StudioTarget(string App, string Title, string? Folder, int X, int Y, int Width, int Height, bool Maximized)
{
    [System.Text.Json.Serialization.JsonIgnore] public nint Handle { get; init; }
    public string? DisplayName { get; init; }
    public string? Executable { get; init; }
    public bool Minimized { get; init; }
    public long WindowId { get; init; }
    public int ProcessId { get; init; }
    public long ProcessStarted { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string[] KnownFolders { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public string AppKey => Executable ?? App;
}
internal record SavedDesk(string Name, string Note, string[] Links, StudioTarget[] Windows)
{
    public override string ToString() => Name;
}

internal static class StudioDesktop
{
    private delegate bool Visitor(nint window, nint unused);
    [DllImport("user32")] private static extern bool EnumWindows(Visitor callback, nint unused);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool IsZoomed(nint window);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("user32")] private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder title, int count);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int mode);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        internal int Length, Flags, ShowCommand, MinX, MinY, MaxX, MaxY;
        internal Native.RectPixels NormalPosition;
    }

    internal static List<StudioTarget> Windows()
    {
        var folders = new Dictionary<nint, List<string>>();
        dynamic? shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
        try
        {
            foreach (dynamic item in shell!.Windows())
            {
                try
                {
                    if (!Uri.TryCreate((string)item.LocationURL, UriKind.Absolute, out Uri? uri) || !uri.IsFile) continue;
                    var handle = (nint)(int)item.HWND;
                    if (!folders.TryGetValue(handle, out var paths)) folders[handle] = paths = [];
                    paths.Add(uri.LocalPath);
                }
                catch (COMException) { }
            }
        }
        finally { if (shell != null) Marshal.ReleaseComObject(shell); }
        var result = new List<StudioTarget>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || h == GetShellWindow() || Native.IsOwnWindow(h) ||
                (GetWindowLong(h, -20) & 0x80) != 0 ||
                DwmGetWindowAttribute(h, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0 ||
                !Native.GetWindowRect(h, out var r)) return true;
            bool minimized = IsIconic(h);
            var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            bool hasPlacement = minimized && GetWindowPlacement(h, ref placement);
            if (hasPlacement)
            {
                r = placement.NormalPosition;
                var screen = Forms.Screen.FromRectangle(Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                int x = screen.WorkingArea.Left - screen.Bounds.Left, y = screen.WorkingArea.Top - screen.Bounds.Top;
                r.Left += x;
                r.Right += x;
                r.Top += y;
                r.Bottom += y;
            }
            var title = new StringBuilder(512);
            if (GetWindowText(h, title, title.Capacity) == 0 || r.Right <= r.Left || r.Bottom <= r.Top) return true;
            GetWindowThreadProcessId(h, out int pid);
            try
            {
                using var process = Process.GetProcessById(pid);
                string app = process.ProcessName;
                if (app.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)) return true;
                string? executable = null;
                string? displayName = null;
                long started = 0;
                try { started = process.StartTime.ToUniversalTime().Ticks; }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
                try
                {
                    var module = process.MainModule;
                    executable = module?.FileName;
                    displayName = module?.FileVersionInfo.FileDescription;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
                var paths = folders.GetValueOrDefault(h);
                result.Add(new(app, title.ToString(), paths?.LastOrDefault(), r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                    IsZoomed(h) || hasPlacement && (placement.Flags & 2) != 0)
                {
                    Handle = h, Executable = executable, Minimized = minimized,
                    WindowId = h.ToInt64(), ProcessId = pid, ProcessStarted = started, KnownFolders = paths?.ToArray() ?? [],
                    DisplayName = app.Equals("explorer", StringComparison.OrdinalIgnoreCase) ? "Проводник" : displayName
                });
            }
            catch (ArgumentException) { }
            return true;
        }, 0);
        return result;
    }

    private static bool SameApp(StudioTarget saved, StudioTarget live) =>
        string.Equals(saved.App, live.App, StringComparison.OrdinalIgnoreCase) &&
        (saved.Executable is null || live.Executable is null ||
         string.Equals(saved.Executable, live.Executable, StringComparison.OrdinalIgnoreCase));

    private static bool SameWindow(StudioTarget saved, StudioTarget live) =>
        saved.WindowId != 0 && saved.WindowId == live.WindowId && saved.ProcessId == live.ProcessId &&
        saved.ProcessStarted != 0 && saved.ProcessStarted == live.ProcessStarted && SameApp(saved, live);

    private static bool SameFolder(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);

    internal static async Task<string> Restore(SavedDesk desk)
    {
        var used = new HashSet<nint>();
        var missing = new List<string>();
        var live = Windows();
        var reserved = live.Where(w => desk.Windows.Any(saved => SameWindow(saved, w))).Select(w => w.Handle).ToHashSet();
        var launched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var saved in desk.Windows)
        {
            bool IsApp(StudioTarget w) => SameApp(saved, w);
            bool Available(StudioTarget w) => !used.Contains(w.Handle) && !reserved.Contains(w.Handle) && IsApp(w);
            StudioTarget[] Matches()
            {
                var exact = live.FirstOrDefault(w => !used.Contains(w.Handle) && SameWindow(saved, w));
                if (exact is not null) return [exact];
                return live.Where(w => Available(w) && (saved.Folder is { } folder && w.KnownFolders.Length > 0
                    ? w.KnownFolders.Any(path => SameFolder(path, folder))
                    : w.Title == saved.Title)).ToArray();
            }
            var matches = Matches();
            if (matches.Length == 0 && saved.Folder != null && Directory.Exists(saved.Folder))
            {
                var start = new ProcessStartInfo("explorer.exe"); start.ArgumentList.Add(saved.Folder); Process.Start(start);
                for (int i = 0; i < 20 && matches.Length == 0; i++) { await Task.Delay(150); live = Windows(); matches = Matches(); }
            }
            else if (matches.Length == 0 && saved.Folder is null && !live.Any(IsApp) &&
                saved.Executable is { } exe && Path.IsPathFullyQualified(exe) && File.Exists(exe) && launched.Add(saved.AppKey))
            {
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                    for (int i = 0; i < 20 && !live.Any(IsApp); i++) { await Task.Delay(150); live = Windows(); }
                    matches = Matches();
                }
                catch (Win32Exception) { }
            }
            if (matches.Length == 0 && saved.Folder is null && desk.Windows.Count(IsApp) == 1)
                matches = live.Where(Available).ToArray();
            if (matches.Length > 1 && saved.Folder is not null)
            {
                matches = matches.OrderBy(w => Math.Abs((long)w.X - saved.X) + Math.Abs((long)w.Y - saved.Y))
                    .Take(1).ToArray();
            }
            if (matches.Length != 1) { missing.Add(saved.Title); continue; }
            var h = matches[0].Handle;
            used.Add(h);
            var box = new Drawing.Rectangle(saved.X, saved.Y, saved.Width, saved.Height);
            var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.Bounds.Contains(box.Left + box.Width / 2, box.Top + box.Height / 2)) ?? Forms.Screen.PrimaryScreen!;
            var area = screen.WorkingArea;
            int width = Math.Min(area.Width, box.Width), height = Math.Min(area.Height, box.Height);
            ShowWindow(h, 9);
            if (!SetWindowPos(h, 0, Math.Clamp(box.X, area.Left, area.Right - width), Math.Clamp(box.Y, area.Top, area.Bottom - height), width, height, 0x14)) missing.Add(saved.Title);
            if (saved.Maximized) ShowWindow(h, 3);
            if (saved.Minimized) ShowWindow(h, 7);
        }
        return missing.Count == 0 ? $"Окна восстановлены: {used.Count}." : "Проверь окна: " + string.Join(", ", missing);
    }
}
