using System.Windows;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>Asks a yes/no question. Closing it in any other way than with the confirm button means no.</summary>
internal partial class ConfirmCard : Card
{
    // Asynchronously: whoever is waiting may open the next card, which must not happen in the middle of closing this one.
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _confirmed;

    public ConfirmCard(string title, string message, string detail, string confirmText, string cancelText)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        DetailText.Text = detail;
        DetailBox.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
    }

    /// <summary>Completes when the card closes; true if the user confirmed.</summary>
    public Task<bool> Result => _result.Task;

    public override bool ClosesOnClickOutside => false;

    /// <summary>"Cancel", so a stray Enter or Space never deletes anything.</summary>
    public override void SetInitialFocus() => CancelButton.Focus();

    public override void OnClosed() => _result.TrySetResult(_confirmed);

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        _confirmed = true;
        Close();
    }
}
