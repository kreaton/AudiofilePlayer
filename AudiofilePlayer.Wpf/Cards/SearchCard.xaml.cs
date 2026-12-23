using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudiofilePlayer.Core;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>Finds a track by artist, album or title, and plays it.</summary>
internal partial class SearchCard : Card
{
    private const int MaxResults = 100;

    private readonly PlayerViewModel _vm;

    public SearchCard(PlayerViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _vm.SearchIndexReady += OnSearchIndexReady;
        RunSearch();
    }

    public override void SetInitialFocus() => SearchBox.Focus();

    public override void OnClosed() => _vm.SearchIndexReady -= OnSearchIndexReady;

    private void OnSearchIndexReady(object? sender, EventArgs e) => RunSearch();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RunSearch();

    private void RunSearch()
    {
        string? selected = (List.SelectedItem as TrackSummary)?.FilePath;
        var results = _vm.SearchTracks(SearchBox.Text, MaxResults);

        List.ItemsSource = results;
        List.SelectedItem = results.FirstOrDefault(t => t.FilePath == selected) ?? results.FirstOrDefault();
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);

        string count = !_vm.HasTracks ? "No tracks loaded"
            : results.Count == 0 ? "No matches"
            : results.Count == MaxResults ? $"First {MaxResults} tracks - type more to narrow it down"
            : results.Count == 1 ? "1 track"
            : $"{results.Count} tracks";
        Hint.Text = _vm.IsSearchIndexReady ? count : count + " (still reading tags, some may be missing)";
    }

    private void MoveSelection(int delta)
    {
        if (List.Items.Count == 0) return;
        List.SelectedIndex = Math.Clamp(List.SelectedIndex + delta, 0, List.Items.Count - 1);
        List.ScrollIntoView(List.SelectedItem);
    }

    private void PlaySelection()
    {
        if (List.SelectedItem is not TrackSummary track) return;
        Close();
        _vm.PlayTrack(track.FilePath);
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlaySelection();

    // Double-clicking a row plays it; the scrollbar and empty space must not.
    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem)
            PlaySelection();
    }

    /// <summary>These keys drive the list from anywhere in the card; anything else is typed into the search box.</summary>
    public override void HandleKey(KeyEventArgs e)
    {
        if (e.Key != Key.Tab && List.IsKeyboardFocusWithin) SearchBox.Focus();     // a row was clicked

        switch (e.Key)
        {
            case Key.Enter: PlaySelection(); break;
            case Key.Down: MoveSelection(1); break;
            case Key.Up: MoveSelection(-1); break;
            case Key.PageDown: MoveSelection(8); break;
            case Key.PageUp: MoveSelection(-8); break;
            default: base.HandleKey(e); return;
        }
        e.Handled = true;
    }
}
