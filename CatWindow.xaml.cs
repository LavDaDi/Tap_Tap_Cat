using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TapTapCat;

public partial class CatWindow : Window
{
    private const double PeekOffset = 90;

    internal bool IsExpanded { get; private set; } = true;
    internal event Action? RevealRequested;

    public CatWindow()
    {
        InitializeComponent();
    }

    internal void SetExpanded(bool expanded, bool animate)
    {
        if (expanded == IsExpanded)
            return;

        IsExpanded = expanded;
        Cursor = expanded ? Cursors.Arrow : Cursors.Hand;
        if (!expanded)
            Sprite.StopTapping();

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

    internal void Tap(bool left) => Sprite.Tap(left);

    internal void Mew() => Sprite.Mew();

    private void RevealOnClick(object sender, MouseButtonEventArgs e)
    {
        if (IsExpanded)
            return;

        RevealRequested?.Invoke();
        e.Handled = true;
    }
}
