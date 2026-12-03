using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TapTapCat;

public partial class CatSprite : UserControl
{
    private readonly DispatcherTimer blinkTimer;
    private readonly DispatcherTimer mouthTimer;
    private bool blinking;

    public CatSprite()
    {
        InitializeComponent();
        blinkTimer = new DispatcherTimer();
        blinkTimer.Tick += Blink;
        mouthTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        mouthTimer.Tick += (_, _) => EndMeow();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                ScheduleBlink();
            else
            {
                blinkTimer.Stop();
                EndMeow();
            }
        };
        Unloaded += (_, _) =>
        {
            blinkTimer.Stop();
            EndMeow();
        };
    }

    internal void Tap(bool left)
    {
        if (!IsVisible)
            return;

        var paw = left ? LeftPaw : RightPaw;
        var hit = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(-4, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(17, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(42))));
        hit.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(113)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        paw.BeginAnimation(TranslateTransform.YProperty, hit);
    }

    internal void Mew()
    {
        Smile.Visibility = Visibility.Collapsed;
        MeowMouth.Visibility = Visibility.Visible;
        mouthTimer.Start();
    }

    private void EndMeow()
    {
        mouthTimer.Stop();
        Smile.Visibility = Visibility.Visible;
        MeowMouth.Visibility = Visibility.Collapsed;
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
