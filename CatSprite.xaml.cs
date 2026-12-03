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

    internal bool CanMeow => IsVisible && !sleeping;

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

    internal void ApplyAppearance(PetSettings settings)
    {
        double scale = settings.SizePercent / 100.0;
        LayoutTransform = new ScaleTransform(scale, scale);
        Mirror.ScaleX = settings.Edge == ScreenEdge.Left ? -1 : 1;
        Bow.Visibility = settings.Accessory == CatAccessory.Bow ? Visibility.Visible : Visibility.Collapsed;
        Hat.Visibility = settings.Accessory == CatAccessory.Hat ? Visibility.Visible : Visibility.Collapsed;
        ApplyAccessoryPlacement(CatAccessory.Bow, settings.BowPlacement);
        ApplyAccessoryPlacement(CatAccessory.Hat, settings.HatPlacement);

        (Color fur, Color patch) = settings.Coat switch
        {
            CatCoat.Ginger => (Color.FromRgb(255, 207, 159), Color.FromRgb(216, 138, 98)),
            CatCoat.Gray => (Color.FromRgb(215, 222, 234), Color.FromRgb(149, 161, 185)),
            _ => (Color.FromRgb(255, 248, 236), Color.FromRgb(221, 201, 236))
        };
        Artwork.Resources["Fur"] = new SolidColorBrush(fur);
        Artwork.Resources["Lavender"] = new SolidColorBrush(patch);
    }

    internal void ApplyAccessoryPlacement(CatAccessory accessory, AccessoryPlacement placement)
    {
        var anchor = AccessoryPlacement.DefaultFor(accessory);
        Matrix transform = Matrix.Identity;
        transform.ScaleAt(placement.Scale, placement.Scale, anchor.X, anchor.Y);
        transform.RotateAt(placement.Angle, anchor.X, anchor.Y);
        transform.Translate(placement.X - anchor.X, placement.Y - anchor.Y);
        (accessory == CatAccessory.Hat ? Hat : Bow).RenderTransform = new MatrixTransform(transform);
    }

    internal GeneralTransform AccessoryCoordinates(Visual target) => Body.TransformToVisual(target);

    internal void SetSleeping(bool value, bool animate = true)
    {
        if (sleeping == value)
            return;

        sleeping = value;
        if (sleeping)
            StopTapping();

        ApplyPose(animate && IsVisible);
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

        // The entire sprite mirrors on the left edge, including the paws.
        if (Mirror.ScaleX < 0)
            left = !left;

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
        if (!CanMeow)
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

    internal void EndMeow()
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
