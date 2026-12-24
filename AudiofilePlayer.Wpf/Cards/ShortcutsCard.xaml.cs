using System.Windows.Input;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>The keyboard shortcuts; F1 opens and closes it.</summary>
internal partial class ShortcutsCard : Card
{
    public ShortcutsCard() => InitializeComponent();

    public override void SetInitialFocus() => CloseButton.Focus();

    public override void HandleKey(KeyEventArgs e)
    {
        if (e.Key != Key.F1)
        {
            base.HandleKey(e);
            return;
        }
        if (!e.IsRepeat) Close();
        e.Handled = true;
    }
}
