using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>The favorite folders: open one, or remove it from the list.</summary>
internal partial class FavoritesCard : Card
{
    private readonly PlayerViewModel _vm;

    public FavoritesCard(PlayerViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        LoadFavorites(selectPath: _vm.IsFavorite ? _vm.FolderText : null);
    }

    public override void SetInitialFocus() => FocusRow();

    /// <summary>Fills the list and selects <paramref name="selectPath"/>, or else the first folder that can be opened.</summary>
    private void LoadFavorites(string? selectPath)
    {
        var favorites = _vm.GetFavorites();
        List.ItemsSource = favorites;
        List.SelectedItem =
            favorites.FirstOrDefault(f => string.Equals(f.Path, selectPath, StringComparison.OrdinalIgnoreCase))
            ?? favorites.FirstOrDefault(f => f.IsAvailable)
            ?? favorites.FirstOrDefault();
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);

        int missing = favorites.Count(f => !f.IsAvailable);
        Hint.Text = favorites.Count == 0
            ? "No favorites yet. Open a folder and click the star before its name to add it here."
            : (favorites.Count == 1 ? "1 folder" : $"{favorites.Count} folders")
              + (missing > 0 ? $" ({missing} not available right now, shown dimmed)" : "");
        UpdateOpenButton();
    }

    private void FocusRow()
    {
        if (List.SelectedItem != null
            && List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) is ListBoxItem row)
            row.Focus();
        else
            List.Focus();
    }

    private void UpdateOpenButton() =>
        OpenButton.IsEnabled = List.SelectedItem is FavoriteFolder { IsAvailable: true } && !_vm.IsBusy;

    private async void OpenSelection()
    {
        // Check again: a drive can have been unplugged while the card was open.
        if (List.SelectedItem is not FavoriteFolder favorite || _vm.IsBusy) return;
        if (!Directory.Exists(favorite.Path))
        {
            LoadFavorites(favorite.Path);
            return;
        }
        Close();
        await _vm.OpenFavoriteAsync(favorite.Path);
    }

    private void RemoveFavorite(FavoriteFolder favorite)
    {
        int index = List.Items.IndexOf(favorite);
        _vm.RemoveFavorite(favorite.Path);
        LoadFavorites(selectPath: null);
        if (List.Items.Count > 0)
            List.SelectedIndex = Math.Clamp(index, 0, List.Items.Count - 1);
        UpdateOpenButton();
        Dispatcher.BeginInvoke(FocusRow, DispatcherPriority.Input);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FavoriteFolder favorite) RemoveFavorite(favorite);
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateOpenButton();

    private void Open_Click(object sender, RoutedEventArgs e) => OpenSelection();

    // Double-clicking a row opens it; the remove button, scrollbar and empty space must not.
    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(List, source) is ListBoxItem
            && FindAncestor<Button>(source) == null)
            OpenSelection();
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        return element as T;
    }

    public override void HandleKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when List.IsKeyboardFocusWithin:
                OpenSelection();
                break;
            case Key.Delete when List.SelectedItem is FavoriteFolder favorite:
                RemoveFavorite(favorite);
                break;
            default:
                base.HandleKey(e);      // arrows, Tab and Enter on a focused button work as usual
                return;
        }
        e.Handled = true;
    }
}
