using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TapTapCat;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length, Usage;
        internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        internal ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal static ulong AvailablePhysicalMemory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? status.AvailablePhysical : 0;
    }
    internal const uint ForegroundEvent = 0x0003;
    internal const uint DestroyEvent = 0x8001;

    [Flags]
    internal enum TapInput
    {
        None = 0,
        Left = 1,
        Right = 2,
        OtherMouse = 4,
        Keyboard = 8,
        Mouse = Left | Right | OtherMouse
    }

    internal static nint RootWindow(nint window) => window == 0 ? 0 : GetAncestor(window, 2);

    internal static bool IsOwnWindow(nint window)
    {
        GetWindowThreadProcessId(window, out uint process);
        return process == (uint)Environment.ProcessId;
    }

    internal static nint WatchWindowEvent(uint type, WinEventCallback callback) =>
        SetWinEventHook(type, type, 0, callback, 0, 0, 2); // WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS

    internal static void MakeNonActivating(nint handle, bool clickThrough = false)
    {
        const int extendedStyle = -20;
        const int noActivate = 0x08000000;
        const int toolWindow = 0x00000080;
        const int transparent = 0x00000020;
        int style = GetWindowLong(handle, extendedStyle);
        int previous = SetWindowLong(handle, extendedStyle,
            style | noActivate | toolWindow | (clickThrough ? transparent : 0));
        int error = Marshal.GetLastPInvokeError();
        if (previous == 0 && error != 0)
            throw new Win32Exception(error);
    }

    internal static bool TryGetWorkArea(nint monitor, out RectPixels area)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        bool success = GetMonitorInfo(monitor, ref info);
        area = info.WorkArea;
        return success;
    }

    internal readonly record struct Display(string Id, string DeviceName, RectPixels WorkArea);

    internal static List<Display> GetDisplays()
    {
        var displays = new List<Display>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfoEx(monitor, ref info) && !string.IsNullOrEmpty(info.DeviceName))
            {
                var device = new DisplayDevice { Size = (uint)Marshal.SizeOf<DisplayDevice>() };
                // Use the physical monitor's interface name, since Windows can renumber DISPLAY names.
                string id = EnumDisplayDevices(info.DeviceName, 0, ref device, 1) &&
                    !string.IsNullOrEmpty(device.DeviceId) ? device.DeviceId : info.DeviceName;
                displays.Add(new Display(id, info.DeviceName, info.WorkArea));
            }
            return true;
        }, 0);
        return displays;
    }

    internal static void AnchorToCorner(nint handle, RectPixels area, ScreenEdge edge)
    {
        if (!GetWindowRect(handle, out var window))
            return;

        int x = edge == ScreenEdge.Left ? area.Left : area.Right - (window.Right - window.Left);
        int y = area.Bottom - (window.Bottom - window.Top);
        if (x != window.Left || y != window.Top)
            SetWindowPos(handle, 0, x, y, 0, 0, 0x0015); // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
    }

    internal static void AnchorChat(nint handle, RectPixels area, int petTop, ScreenEdge edge)
    {
        if (!GetWindowRect(handle, out var bounds))
            return;

        const int gap = 8;
        int width = Math.Min(bounds.Right - bounds.Left, area.Right - area.Left);
        int height = Math.Min(bounds.Bottom - bounds.Top, area.Bottom - area.Top);
        int x = edge == ScreenEdge.Left ? area.Left : area.Right - width;
        int y = area.Top;
        if (petTop - gap - height >= area.Top)
            y = Math.Min(petTop - gap, area.Bottom) - height;
        else if (petTop + gap + height <= area.Bottom)
            y = Math.Max(petTop + gap, area.Top);
        SetWindowPos(handle, 0, x, y, width, height, 0x0014); // SWP_NOZORDER | SWP_NOACTIVATE
    }

    internal static void CenterAssistant(nint handle)
    {
        if (!TryGetWorkArea(MonitorFromWindow(handle, 2), out var area) || !GetWindowRect(handle, out var bounds))
            return;

        int width = Math.Min(bounds.Right - bounds.Left, area.Right - area.Left);
        int height = Math.Min(bounds.Bottom - bounds.Top, area.Bottom - area.Top);
        int x = area.Left + (area.Right - area.Left - width) / 2;
        int y = area.Top + (area.Bottom - area.Top - height) / 2;
        SetWindowPos(handle, 0, x, y, width, height, 0x0014);
    }

    internal static bool HasBeenIdleFor(TimeSpan limit)
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.Tick) >= limit.TotalMilliseconds;
    }

    internal static void RegisterInput(nint window)
    {
        if (!SetInputDevices(window, 0x00000100)) // RIDEV_INPUTSINK
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal static void UnregisterInput() => SetInputDevices(0, 0x00000001); // RIDEV_REMOVE

    private static unsafe bool SetInputDevices(nint window, uint flags)
    {
        RawInputDevice* devices = stackalloc RawInputDevice[]
        {
            new() { UsagePage = 1, Usage = 2, Flags = flags, Target = window }, // Mouse
            new() { UsagePage = 1, Usage = 6, Flags = flags, Target = window }  // Keyboard
        };
        return RegisterRawInputDevices(devices, 2, (uint)sizeof(RawInputDevice));
    }

    internal static unsafe TapInput ReadTap(nint rawHandle)
    {
        RawInput input = default;
        uint size = (uint)sizeof(RawInput);
        uint bytes = GetRawInputData(rawHandle, 0x10000003, &input, ref size, (uint)sizeof(RawInputHeader));
        if (bytes == uint.MaxValue || bytes < (uint)sizeof(RawInputHeader) + sizeof(ulong))
            return TapInput.None;

        if (input.Header.Type == 1) // RIM_TYPEKEYBOARD
            return (input.Data.KeyboardFlags & 1) == 0 ? TapInput.Keyboard : TapInput.None;
        if (input.Header.Type != 0) // RIM_TYPEMOUSE
            return TapInput.None;

        ushort buttons = input.Data.MouseButtons;
        TapInput taps = TapInput.None;
        if ((buttons & 0x0001) != 0)
            taps |= TapInput.Left;
        if ((buttons & 0x0004) != 0)
            taps |= TapInput.Right;
        if ((buttons & 0x0150) != 0) // Middle, X1 or X2 down
            taps |= TapInput.OtherMouse;
        return taps;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectPixels
    {
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal RectPixels Bounds, WorkArea;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        internal uint Size;
        internal RectPixels Bounds, WorkArea;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string? DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string? Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string? Description;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string? DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string? Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size, Tick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        internal ushort UsagePage, Usage;
        internal uint Flags;
        internal nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        internal uint Type, Size;
        internal nint Device, Message;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawInputPayload
    {
        [FieldOffset(2)] internal ushort KeyboardFlags;
        [FieldOffset(4)] internal ushort MouseButtons;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInput
    {
        internal RawInputHeader Header;
        internal RawInputPayload Data;
    }

    internal delegate void WinEventCallback(nint hook, uint type, nint window, int objectId, int childId,
        uint thread, uint timestamp);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    internal static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventCallback callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private delegate bool MonitorCallback(nint monitor, nint hdc, nint rect, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint hdc, nint rect, MonitorCallback callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfoEx(nint monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string name, uint index, ref DisplayDevice device, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(nint window, out RectPixels rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern unsafe bool RegisterRawInputDevices(RawInputDevice* devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern unsafe uint GetRawInputData(nint rawInput, uint command, RawInput* data, ref uint size,
        uint headerSize);
}
