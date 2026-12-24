using System.Windows;
using System.Windows.Media.Animation;

namespace AudiofilePlayer.Wpf;

internal static class ViewEffects
{
    public static void FadeIn(UIElement element, double to, int milliseconds) =>
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new QuadraticEase() });
}
