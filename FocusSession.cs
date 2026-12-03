using System;

namespace TapTapCat;

internal enum FocusStatus { Idle, Running, Paused, Completed }

internal sealed class FocusSession(TimeProvider time)
{
    private TimeSpan remaining;
    private long started;

    internal FocusStatus Status { get; private set; }
    internal TimeSpan Remaining => Status == FocusStatus.Running
        ? TimeSpan.FromTicks(Math.Max(0, (remaining - time.GetElapsedTime(started)).Ticks))
        : remaining;

    internal void Start(TimeSpan duration)
    {
        remaining = duration;
        StartClock();
    }

    internal void Pause()
    {
        if (Status != FocusStatus.Running)
            return;

        remaining = Remaining;
        Status = FocusStatus.Paused;
    }

    internal void Resume()
    {
        if (Status == FocusStatus.Paused)
            StartClock();
    }

    private void StartClock()
    {
        started = time.GetTimestamp();
        Status = FocusStatus.Running;
    }

    internal void Cancel()
    {
        remaining = TimeSpan.Zero;
        Status = FocusStatus.Idle;
    }

    internal bool CompleteIfDue()
    {
        if (Status != FocusStatus.Running || Remaining > TimeSpan.Zero)
            return false;

        remaining = TimeSpan.Zero;
        Status = FocusStatus.Completed;
        return true;
    }
}
