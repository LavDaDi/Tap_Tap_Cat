using System;
using System.Collections.Generic;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TapTapCat;

internal sealed class DesktopPresence : IDisposable
{
    private readonly CatWindow cat;
    private readonly HwndSource source;
    private readonly nint handle;
    private readonly HashSet<nint> expandedWindows = [];
    private readonly DispatcherTimer positionTimer;
    private readonly Native.WinEventCallback windowEvent;
    private readonly nint foregroundHook;
    private readonly nint destroyHook;
    private nint currentWindow;
    private bool expandFirstWindow;
    private bool nextLeft = true;
    private long lastLeftTap = -100;
    private long lastRightTap = -100;
    private bool disposed;
    private PetSettings settings;

    internal long TapCount { get; private set; }

    internal DesktopPresence(CatWindow cat, nint startingWindow, PetSettings settings)
    {
        this.cat = cat;
        this.settings = settings;
        handle = new WindowInteropHelper(cat).EnsureHandle();
        source = HwndSource.FromHwnd(handle);
        Native.MakeNonActivating(handle);
        Native.RegisterInput(handle);
        source.AddHook(WindowMessage);
        cat.RevealRequested += Reveal;

        currentWindow = Native.RootWindow(startingWindow);
        expandFirstWindow = currentWindow == 0;
        if (currentWindow != 0)
            expandedWindows.Add(currentWindow);

        windowEvent = OnWindowEvent;
        foregroundHook = Native.WatchWindowEvent(Native.ForegroundEvent, windowEvent);
        destroyHook = Native.WatchWindowEvent(Native.DestroyEvent, windowEvent);
        positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        positionTimer.Tick += UpdatePlacement;
        positionTimer.Start();
        UpdateIdleState();
        PlaceCat();
    }

    private void OnWindowEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint timestamp)
    {
        if (disposed || window == 0 || objectId != 0 || childId != 0)
            return;

        if (type == Native.DestroyEvent)
        {
            expandedWindows.Remove(window);
            if (currentWindow == window)
                currentWindow = 0;
        }
        else
            UpdateForeground();
    }

    private void UpdateForeground()
    {
        nint foreground = Native.RootWindow(Native.GetForegroundWindow());
        if (foreground == 0 || foreground == currentWindow || Native.IsOwnWindow(foreground))
            return;

        currentWindow = foreground;
        if (expandFirstWindow)
        {
            expandedWindows.Add(currentWindow);
            expandFirstWindow = false;
        }
        PlaceCat();
        cat.SetExpanded(expandedWindows.Contains(currentWindow), animate: true);
    }

    private void UpdatePlacement(object? sender, EventArgs e)
    {
        if (destroyHook == 0)
            expandedWindows.RemoveWhere(window => !Native.IsWindow(window));
        UpdateForeground();
        UpdateIdleState();
        PlaceCat();
    }

    internal void ApplySettings(PetSettings value)
    {
        settings = value;
        UpdateIdleState();
        PlaceCat();
    }

    internal void UpdateIdleState() => cat.SetSleeping(settings.SleepSeconds > 0 &&
        Native.HasBeenIdleFor(TimeSpan.FromSeconds(settings.SleepSeconds)));

    internal void PlaceCat()
    {
        if (disposed)
            return;

        if (!TryGetWorkArea(out var workArea))
            return;

        // Moving to a different monitor can resize the HWND during WM_DPICHANGED.
        // Read its new pixel dimensions before snapping it to the final corner.
        Native.AnchorToCorner(handle, workArea, settings.Edge);
        Native.AnchorToCorner(handle, workArea, settings.Edge);
    }

    internal void PlaceNotice(nint notice)
    {
        if (!TryGetWorkArea(out var area))
            return;

        if (cat.IsVisible && Native.GetWindowRect(handle, out var catBounds))
            area.Bottom = Math.Max(area.Top, catBounds.Top - 8);
        Native.AnchorToCorner(notice, area, settings.Edge);
        Native.AnchorToCorner(notice, area, settings.Edge);
    }

    internal void PlaceChat(nint chat)
    {
        if (TryGetWorkArea(out var area) && Native.GetWindowRect(handle, out var petBounds))
        {
            Native.AnchorChat(chat, area, petBounds.Top, settings.Edge);
            Native.AnchorChat(chat, area, petBounds.Top, settings.Edge);
        }
    }

    private bool TryGetWorkArea(out Native.RectPixels area)
    {
        if (settings.Monitor is not null)
        {
            foreach (var display in Native.GetDisplays())
            {
                if (display.Id == settings.Monitor)
                {
                    area = display.WorkArea;
                    return true;
                }
            }
        }

        nint monitor = Native.MonitorFromWindow(currentWindow != 0 ? currentWindow : handle, 2);
        return Native.TryGetWorkArea(monitor, out area);
    }

    private void Reveal()
    {
        UpdateForeground();
        if (currentWindow != 0)
            expandedWindows.Add(currentWindow);
        cat.SetExpanded(true, animate: true);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x0021: // WM_MOUSEACTIVATE
                handled = true;
                return 3; // MA_NOACTIVATE
            case 0x00FF: // WM_INPUT
                if (cat.IsVisible)
                    Tap(Native.ReadTap(lParam));
                break;
        }
        return 0;
    }

    private void Tap(Native.TapInput input)
    {
        if (input == Native.TapInput.None)
            return;

        cat.SetSleeping(false);
        UpdateForeground();
        if (!cat.IsExpanded)
            return;

        if (!settings.Taps.HasFlag(TapSources.Mouse))
            input &= ~Native.TapInput.Mouse;
        if (!settings.Taps.HasFlag(TapSources.Keyboard))
            input &= ~Native.TapInput.Keyboard;

        if ((input & (Native.TapInput.Keyboard | Native.TapInput.OtherMouse)) != 0)
        {
            input |= nextLeft ? Native.TapInput.Left : Native.TapInput.Right;
            nextLeft = !nextLeft;
        }

        long now = Environment.TickCount64;
        if ((input & Native.TapInput.Left) != 0 && now - lastLeftTap >= 65)
        {
            lastLeftTap = now;
            cat.Tap(left: true);
            TapCount++;
        }
        if ((input & Native.TapInput.Right) != 0 && now - lastRightTap >= 65)
        {
            lastRightTap = now;
            cat.Tap(left: false);
            TapCount++;
        }
    }

    public void Dispose()
    {
        disposed = true;
        positionTimer.Stop();
        cat.RevealRequested -= Reveal;
        if (foregroundHook != 0)
            Native.UnhookWinEvent(foregroundHook);
        if (destroyHook != 0)
            Native.UnhookWinEvent(destroyHook);
        if (!source.IsDisposed)
            source.RemoveHook(WindowMessage);
        Native.UnregisterInput();
    }
}
