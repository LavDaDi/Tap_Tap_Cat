using System;
using System.Windows;
using System.Windows.Input;

namespace TapTapCat;

public partial class CatWindow : Window
{
    internal bool IsExpanded { get; private set; } = true;
    internal bool CanMeow => Sprite.CanMeow;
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
        Sprite.SetPeeking(!expanded, animate && IsVisible);
    }

    internal void Tap(bool left) => Sprite.Tap(left);

    internal void ApplyAppearance(PetSettings settings)
    {
        Sprite.SetDisplayScale(settings.SizePercent / 100.0);
        Sprite.ApplyAppearance(settings);
        UpdateLayout();
    }

    internal void SetSleeping(bool sleeping) => Sprite.SetSleeping(sleeping);

    internal bool Mew() => Sprite.Mew();

    internal void StopMeow() => Sprite.EndMeow();

    private void RevealOnClick(object sender, MouseButtonEventArgs e)
    {
        if (IsExpanded)
            return;

        RevealRequested?.Invoke();
        e.Handled = true;
    }
}
