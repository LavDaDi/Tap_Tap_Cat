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

    internal void SetDisplayScale(double scale)
    {
        if (LayoutTransform is not ScaleTransform current || current.ScaleX != scale)
            LayoutTransform = new ScaleTransform(scale, scale);
    }

    internal void ApplyAppearance(PetSettings settings)
    {
        Mirror.ScaleX = settings.Edge == ScreenEdge.Left ? -1 : 1;
        Bow.Visibility = settings.Accessory == CatAccessory.Bow ? Visibility.Visible : Visibility.Collapsed;
        Hat.Visibility = settings.Accessory == CatAccessory.Hat ? Visibility.Visible : Visibility.Collapsed;
        ApplyAccessoryPlacement(CatAccessory.Bow, settings.BowPlacement);
        ApplyAccessoryPlacement(CatAccessory.Hat, settings.HatPlacement);

        bool wasCustom = CustomImage.Source is not null;
        var image = settings.Character == PetCharacter.Custom ? settings.CustomAvatar : null;
        bool isCustom = image is not null;
        var character = settings.Character == PetCharacter.Custom && !isCustom ? PetCharacter.Cat : settings.Character;
        CustomImage.Source = image;
        CustomImage.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        BuiltInFace.Visibility = TapPaws.Visibility = GripPaws.Visibility = SleepPaws.Visibility =
            isCustom ? Visibility.Collapsed : Visibility.Visible;
        if (image is not null)
        {
            double fit = Math.Min(150.0 / image.PixelWidth, 132.0 / image.PixelHeight);
            CustomImage.Width = image.PixelWidth * fit;
            CustomImage.Height = image.PixelHeight * fit;
            Canvas.SetLeft(CustomImage, 94 - CustomImage.Width / 2);
            Canvas.SetTop(CustomImage, 134.5 - CustomImage.Height);
        }
        if (wasCustom != isCustom)
        {
            StopTapping();
            RefreshRestPose();
        }

        bool isCat = character == PetCharacter.Cat;
        CatModel.Visibility = isCat ? Visibility.Visible : Visibility.Collapsed;
        KroshModel.Visibility = character == PetCharacter.Krosh ? Visibility.Visible : Visibility.Collapsed;
        YozhikModel.Visibility = character == PetCharacter.Yozhik ? Visibility.Visible : Visibility.Collapsed;
        NyushaModel.Visibility = character == PetCharacter.Nyusha ? Visibility.Visible : Visibility.Collapsed;
        BarashModel.Visibility = character == PetCharacter.Barash ? Visibility.Visible : Visibility.Collapsed;
        RoundEyeWhites.Visibility = isCat || character == PetCharacter.Yozhik ? Visibility.Collapsed : Visibility.Visible;
        SmileLine.Visibility = CatModel.Visibility;
        RoundSmile.Visibility = isCat ? Visibility.Collapsed : Visibility.Visible;
        KroshTeeth.Visibility = KroshModel.Visibility;
        Canvas.SetTop(MeowMouth, isCat ? 107 : 112);
        Canvas.SetTop(SleepMouth, isCat ? 0 : 4);

        (Color fur, Color patch) = settings.Coat switch
        {
            CatCoat.Ginger => (Color.FromRgb(255, 207, 159), Color.FromRgb(216, 138, 98)),
            CatCoat.Gray => (Color.FromRgb(215, 222, 234), Color.FromRgb(149, 161, 185)),
            _ => (Color.FromRgb(255, 248, 236), Color.FromRgb(221, 201, 236))
        };
        (Color limbs, Color pads) = character switch
        {
            PetCharacter.Krosh => (Color.FromRgb(120, 215, 242), Color.FromRgb(159, 228, 249)),
            PetCharacter.Yozhik => (Color.FromRgb(230, 138, 168), Color.FromRgb(205, 103, 148)),
            PetCharacter.Nyusha => (Color.FromRgb(248, 181, 197), Color.FromRgb(224, 122, 153)),
            PetCharacter.Barash => (Color.FromRgb(203, 170, 228), Color.FromRgb(170, 129, 199)),
            _ => (fur, Color.FromRgb(250, 158, 159))
        };
        Artwork.Resources["Fur"] = new SolidColorBrush(limbs);
        Artwork.Resources["Lavender"] = new SolidColorBrush(patch);
        Artwork.Resources["LimbPads"] = new SolidColorBrush(pads);
        Artwork.Resources["LimbCreases"] = new SolidColorBrush(isCat ? Color.FromRgb(249, 198, 196) : pads);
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
        else if (CustomImage.Source is null)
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
        if (!IsVisible || sleeping || peeking)
            return;

        if (CustomImage.Source is not null)
        {
            AvatarTap.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(3, 0, TimeSpan.FromMilliseconds(145))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
            return;
        }

        // The entire sprite mirrors on the left edge, including the paws.
        if (Mirror.ScaleX < 0)
            left = !left;

        // As the wrist turns, the raised palm folds into the pose that rests on the edge.
        AnimatePawPose(left ? LeftPalm : RightPalm, raised: 1, pressed: 0);
        AnimatePawPose(left ? LeftContact : RightContact, raised: 0, pressed: 1);
    }

    private void StopTapping()
    {
        AvatarTap.BeginAnimation(TranslateTransform.YProperty, null);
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
        if (!CanMeow || CustomImage.Source is not null)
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
