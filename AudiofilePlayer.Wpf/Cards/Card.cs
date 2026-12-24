using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>
/// A card shown on top of the window by <see cref="CardHost"/>, which takes care of opening, closing, focus and
/// blocking the window behind it. A new card is made each time one is opened, so it always starts fresh.
/// </summary>
internal abstract class Card : UserControl
{
    protected Card() => SetResourceReference(StyleProperty, "InWindowCard");

    /// <summary>The host while the card is open; set by the host.</summary>
    internal CardHost? Host { get; set; }

    /// <summary>False for a question that must be answered: a stray click next to it is then ignored.</summary>
    public virtual bool ClosesOnClickOutside => true;

    /// <summary>Closes the card; does nothing if it is no longer open.</summary>
    protected void Close() => Host?.Close();

    protected void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Puts the keyboard focus where it belongs when the card opens.</summary>
    public abstract void SetInitialFocus();

    /// <summary>Gets every key press in the window first, while the card is open. Keys not marked as handled work as usual.</summary>
    public virtual void HandleKey(KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Close();
        e.Handled = true;
    }

    /// <summary>The card has been closed, in whatever way.</summary>
    public virtual void OnClosed() { }
}
