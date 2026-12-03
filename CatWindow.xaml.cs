using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TapTapCat;

public partial class CatWindow : Window
{
    private const double PeekOffset = 100;
    private readonly DispatcherTimer blinkTimer;
    private readonly DispatcherTimer mouthTimer;
    private bool blinking;

    internal bool IsExpanded { get; private set; } = true;
    internal event Action? RevealRequested;

    public CatWindow()
    {
        InitializeComponent();
        blinkTimer = new DispatcherTimer();
        blinkTimer.Tick += Blink;
        mouthTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        mouthTimer.Tick += (_, _) =>
        {
            mouthTimer.Stop();
            Smile.Visibility = Visibility.Visible;
            MeowMouth.Visibility = Visibility.Collapsed;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                ScheduleBlink();
            else
                blinkTimer.Stop();
        };
        Closed += (_, _) =>
        {
            blinkTimer.Stop();
            mouthTimer.Stop();
        };
    }

    internal void SetExpanded(bool expanded, bool animate)
    {
        if (expanded == IsExpanded)
            return;

        IsExpanded = expanded;
        Cursor = expanded ? Cursors.Arrow : Cursors.Hand;
        double previous = Slide.X;
        Slide.BeginAnimation(TranslateTransform.XProperty, null);
        Slide.X = expanded ? 0 : PeekOffset;
        if (animate && IsVisible)
        {
            var movement = new DoubleAnimation(previous, Slide.X, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            Slide.BeginAnimation(TranslateTransform.XProperty, movement);
        }
    }

    internal void Tap(bool left)
    {
        if (!IsVisible)
            return;

        var paw = left ? LeftPaw : RightPaw;
        var hit = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(-8, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(6, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(48))));
        hit.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(125)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        paw.BeginAnimation(TranslateTransform.YProperty, hit);
    }

    internal void Mew()
    {
        Smile.Visibility = Visibility.Collapsed;
        MeowMouth.Visibility = Visibility.Visible;
        mouthTimer.Start();
    }

    private void RevealOnClick(object sender, MouseButtonEventArgs e)
    {
        if (IsExpanded)
            return;

        RevealRequested?.Invoke();
        e.Handled = true;
    }

    private void Blink(object? sender, EventArgs e)
    {
        if (blinking)
        {
            ScheduleBlink();
            return;
        }

        blinking = true;
        OpenEyes.Visibility = Visibility.Collapsed;
        ClosedEyes.Visibility = Visibility.Visible;
        blinkTimer.Interval = TimeSpan.FromMilliseconds(135);
    }

    private void ScheduleBlink()
    {
        blinking = false;
        OpenEyes.Visibility = Visibility.Visible;
        ClosedEyes.Visibility = Visibility.Collapsed;
        blinkTimer.Interval = TimeSpan.FromSeconds(Random.Shared.Next(3, 8));
        blinkTimer.Start();
    }
}
