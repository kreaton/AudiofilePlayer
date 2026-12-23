using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>Dims the window and shows one <see cref="Card"/> on top of it. Opening another card closes the first.</summary>
internal sealed class CardHost : Grid
{
    public static readonly DependencyProperty BehindProperty =
        DependencyProperty.Register(nameof(Behind), typeof(UIElement), typeof(CardHost));

    public CardHost()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xB2, 0, 0, 0));
        Visibility = Visibility.Collapsed;
    }

    /// <summary>What is disabled while a card is open.</summary>
    public UIElement? Behind
    {
        get => (UIElement?)GetValue(BehindProperty);
        set => SetValue(BehindProperty, value);
    }

    public Card? Current { get; private set; }

    public bool IsOpen => Current != null;

    public void Show(Card card)
    {
        Close();

        Current = card;
        card.Host = this;
        Children.Add(card);
        if (Behind != null) Behind.IsEnabled = false;
        Visibility = Visibility.Visible;
        ViewEffects.FadeIn(this, 1.0, 160);
        Dispatcher.BeginInvoke(() => { if (Current == card) card.SetInitialFocus(); }, DispatcherPriority.Input);
    }

    /// <summary>Closes the open card, if any.</summary>
    public void Close()
    {
        if (Current is not { } card) return;

        Current = null;
        card.Host = null;
        Children.Remove(card);
        Visibility = Visibility.Collapsed;
        if (Behind != null) Behind.IsEnabled = true;
        Window.GetWindow(this)?.Focus();      // so the keyboard shortcuts work right away
        card.OnClosed();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.OriginalSource == this && Current is { ClosesOnClickOutside: true }) Close();
    }
}
