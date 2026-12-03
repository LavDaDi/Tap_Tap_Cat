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

    internal void SetPeeking(bool peeking, bool animate)
    {
        if (peeking)
            StopTapping();

        TapPaws.IsHitTestVisible = !peeking;
        GripPaws.IsHitTestVisible = peeking;
        Move(BodyTilt, RotateTransform.AngleProperty, peeking ? -35 : 0, animate);
        Move(BodyPosition, TranslateTransform.XProperty, peeking ? 73 : 0, animate);
        Move(BodyPosition, TranslateTransform.YProperty, peeking ? 0 : 24, animate);
        Move(TapPaws, OpacityProperty, peeking ? 0 : 1, animate);
        Move(GripPaws, OpacityProperty, peeking ? 1 : 0, animate);
    }

    private static void Move(DependencyObject target, DependencyProperty property, double value, bool animate)
    {
        var animationTarget = (IAnimatable)target;
        double previous = (double)target.GetValue(property);
        animationTarget.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (animate)
        {
            animationTarget.BeginAnimation(property, new DoubleAnimation(previous, value, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }

    internal void Tap(bool left)
    {
        if (!IsVisible)
            return;

        // As the wrist turns, the raised palm folds into the pose that rests on the edge.
        AnimatePawPose(left ? LeftPalm : RightPalm, raised: 1, pressed: 0);
        AnimatePawPose(left ? LeftContact : RightContact, raised: 0, pressed: 1);
    }

    private void StopTapping()
    {
        LeftPalm.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RightPalm.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        LeftContact.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RightContact.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private static void AnimatePawPose(ScaleTransform pose, double raised, double pressed)
    {
        var hit = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(pose.ScaleY, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(raised, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(15))));
        hit.KeyFrames.Add(new EasingDoubleKeyFrame(pressed, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(42)),
            new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        hit.KeyFrames.Add(new LinearDoubleKeyFrame(pressed, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(82))));
        hit.KeyFrames.Add(new EasingDoubleKeyFrame(raised, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(155)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        pose.BeginAnimation(ScaleTransform.ScaleYProperty, hit);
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
