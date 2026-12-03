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
    private bool sleeping;
    private bool peeking;

    public CatSprite()
    {
        InitializeComponent();
        blinkTimer = new DispatcherTimer();
        blinkTimer.Tick += Blink;
        mouthTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        mouthTimer.Tick += (_, _) => EndMeow();
        IsVisibleChanged += (_, _) => RefreshRestPose();
        Unloaded += (_, _) => StopAmbientAnimations();
    }

    internal void SetSleeping(bool value)
    {
        if (sleeping == value)
            return;

        sleeping = value;
        if (sleeping)
            StopTapping();

        ApplyPose(IsVisible);
        RefreshRestPose();
    }

    private void RefreshRestPose()
    {
        StopAmbientAnimations();
        SleepMouth.Visibility = sleeping ? Visibility.Visible : Visibility.Collapsed;
        if (!IsVisible)
            return;

        if (sleeping)
        {
            OpenEyes.Visibility = Visibility.Collapsed;
            ClosedEyes.Visibility = Visibility.Visible;
            Breath.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, -1.5, TimeSpan.FromSeconds(1.7))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
        }
        else
            ScheduleBlink();
    }

    private void StopAmbientAnimations()
    {
        blinkTimer.Stop();
        Breath.BeginAnimation(TranslateTransform.YProperty, null);
        EndMeow();
    }

    internal void SetPeeking(bool peeking, bool animate)
    {
        this.peeking = peeking;
        if (peeking)
            StopTapping();

        ApplyPose(animate);
    }

    private void ApplyPose(bool animate)
    {
        double sleepOffset = peeking ? 22 : 0;
        var duration = TimeSpan.FromMilliseconds(animate ? (sleeping ? 340 : 240) : 0);
        bool hanging = peeking && !sleeping;
        bool upright = !peeking && !sleeping;

        TapPaws.IsHitTestVisible = upright;
        GripPaws.IsHitTestVisible = hanging;
        SleepPaws.IsHitTestVisible = sleeping;

        Move(BodyTilt, RotateTransform.AngleProperty, sleeping ? -21 : hanging ? -35 : 0, duration);
        Move(BodyPosition, TranslateTransform.XProperty, sleeping ? sleepOffset : hanging ? 73 : 0, duration);
        Move(BodyPosition, TranslateTransform.YProperty, sleeping ? 27 : hanging ? 0 : 24, duration,
            falling: sleeping && peeking);
        Move(TapPawsLowering, TranslateTransform.YProperty, sleeping ? 16 : 0, duration);
        Move(GripPawsLowering, TranslateTransform.YProperty, sleeping ? 32 : 0, duration);
        Move(SleepPawsPosition, TranslateTransform.XProperty, sleepOffset, duration);
        Move(TapPaws, OpacityProperty, upright ? 1 : 0, duration);
        Move(GripPaws, OpacityProperty, hanging ? 1 : 0, duration);
        Move(SleepPaws, OpacityProperty, sleeping ? 1 : 0, duration);
    }

    private static void Move(DependencyObject target, DependencyProperty property, double value, TimeSpan duration,
        bool falling = false)
    {
        var animationTarget = (IAnimatable)target;
        double previous = (double)target.GetValue(property);
        animationTarget.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (duration > TimeSpan.Zero && previous != value)
        {
            animationTarget.BeginAnimation(property, new DoubleAnimation(previous, value, duration)
            {
                EasingFunction = new CubicEase { EasingMode = falling ? EasingMode.EaseIn : EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }

    internal void Tap(bool left)
    {
        if (!IsVisible || sleeping)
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

    internal bool Mew()
    {
        if (!IsVisible || sleeping)
            return false;

        Smile.Visibility = Visibility.Collapsed;
        MeowMouth.Visibility = Visibility.Visible;
        var opening = new DoubleAnimationUsingKeyFrames();
        opening.KeyFrames.Add(new LinearDoubleKeyFrame(0.15, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        opening.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))));
        opening.KeyFrames.Add(new LinearDoubleKeyFrame(0.15, KeyTime.FromTimeSpan(mouthTimer.Interval)));
        MeowOpening.BeginAnimation(ScaleTransform.ScaleYProperty, opening);
        mouthTimer.Stop();
        mouthTimer.Start();
        return true;
    }

    private void EndMeow()
    {
        mouthTimer.Stop();
        MeowOpening.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Smile.Visibility = sleeping ? Visibility.Collapsed : Visibility.Visible;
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
