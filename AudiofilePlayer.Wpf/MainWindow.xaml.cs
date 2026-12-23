using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;
using Microsoft.Win32;
using AudiofilePlayer.Core;
using Velopack;
using Velopack.Sources;

namespace AudiofilePlayer.Wpf;

/// <summary>
/// View code only: window plumbing, the in-window cards (confirmation, about, search), keyboard shortcuts, and the accent/animation effects.
/// All player logic lives in <see cref="PlayerViewModel"/> and AudiofilePlayer.Core.
/// </summary>
internal partial class MainWindow : Window, IDialogService
{
    // Public GitHub repo whose releases BuildRelease.ps1 uploads to
    internal const string RepoUrl = "https://github.com/kreaton/AudiofilePlayer";

    private readonly UpdateManager _updateManager = new(new GithubSource(RepoUrl, accessToken: null, prerelease: false));
    private readonly PlayerViewModel _vm;
    private readonly TrackNotifier _notifier;
    private MediaSession? _mediaSession;
    private TaskCompletionSource<bool>? _confirmation;

    /// <param name="startPath">A folder or file from the command line ("Open with"), or null for the saved folder.</param>
    public MainWindow(string? startPath)
    {
        InitializeComponent();

        _vm = new PlayerViewModel(this, startPath);
        DataContext = _vm;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        ApplyAccent(_vm.Accent, animate: false);

        // Position slider: drag = preview, release = seek; keyboard = seek immediately.
        SeekSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(SeekSlider_MouseDown), true);
        SeekSlider.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(SeekSlider_MouseUp), true);
        SeekSlider.ValueChanged += SeekSlider_ValueChanged;

        VersionText.Text = "v" + AppInfo.Version;
        AboutName.Text = AppInfo.Name;
        AboutVersion.Text = "Version " + AppInfo.Version;

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewDragEnter += OnPreviewDragEnter;
        PreviewDragOver += OnPreviewDragOver;
        PreviewDragLeave += OnPreviewDragLeave;
        PreviewDrop += OnPreviewDrop;
        _vm.SearchIndexReady += (_, _) =>
        {
            if (SearchOverlay.Visibility == Visibility.Visible) RunSearch();
        };
        Loaded += async (_, _) =>
        {
            Focus();      // so the keyboard shortcuts work right away
            await _vm.InitializeAsync();
        };
        Closing += OnClosing;

        // Windows integration: taskbar thumbnail buttons, the media overlay (SMTC), and "now playing" notifications.
        _ = new TaskbarButtons(this, _vm, BringToFront);
        SourceInitialized += (_, _) =>
            _mediaSession = MediaSession.TryCreate(new WindowInteropHelper(this).Handle, _vm, Dispatcher);
        _notifier = new TrackNotifier(() => Dispatcher.BeginInvoke(BringToFront));
        _vm.TrackChanged += (_, _) =>
            // After the StateChanged that follows a track change, so IsPlaying is current.
            Dispatcher.BeginInvoke(NotifyTrack, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ "now playing" notification

    private void NotifyTrack()
    {
        // Only when it is useful: switched on, actually playing, and the window is not already in front of you.
        if (!_vm.TrackNotifications || !_vm.IsPlaying || IsActive || _vm.CurrentInfo == null) return;
        _notifier.Show(_vm.Heading, _vm.SubHeading, _vm.CurrentInfo.CoverArt);
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // ------------------------------------------------------------------ view-model -> view effects

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Accent):
                ApplyAccent(_vm.Accent, animate: true);
                break;
            case nameof(PlayerViewModel.CoverArt):
                FadeIn(CoverCard, 1.0, 350);
                FadeIn(BackdropImage, 0.42, 700);
                break;
        }
    }

    private static void FadeIn(UIElement element, double to, int milliseconds) =>
        element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new QuadraticEase() });

    /// <summary>Retints the UI. The brush instances stay the same, so everything bound to them follows.</summary>
    private void ApplyAccent(Color color, bool animate)
    {
        if (Resources["AccentBrush"] is SolidColorBrush brush && !brush.IsFrozen)
        {
            if (animate)
                brush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(color, TimeSpan.FromMilliseconds(500)) { EasingFunction = new QuadraticEase() });
            else
                brush.Color = color;
        }
        else
        {
            Resources["AccentBrush"] = new SolidColorBrush(color);
        }
    }

    // ------------------------------------------------------------------ position slider

    private void SeekSlider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SeekSlider.IsEnabled) _vm.BeginSeek();
    }

    private void SeekSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm.IsSeeking) _vm.EndSeek(SeekSlider.Value);
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_vm.IsUpdatingPosition) return;                 // the timer moved it, not the user
        if (_vm.IsSeeking) _vm.PreviewSeek(e.NewValue);
        else if (SeekSlider.IsKeyboardFocusWithin) _vm.SeekTo(e.NewValue);
    }

    // ------------------------------------------------------------------ IDialogService

    public Task<bool> ConfirmAsync(string title, string message, string detail, string confirmText, string cancelText = "Cancel")
    {
        _confirmation?.TrySetResult(false);
        CloseCards();      // the taskbar's Delete can ask while a card is open, which would cover the question

        DialogTitle.Text = title;
        DialogMessage.Text = message;
        DialogDetail.Text = detail;
        DialogDetailBox.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;

        _confirmation = new TaskCompletionSource<bool>();
        MainLayer.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        FadeIn(Overlay, 1.0, 160);

        // Focus "Cancel" so a stray Enter or Space never deletes anything.
        Dispatcher.BeginInvoke(new Action(() => CancelButton.Focus()), DispatcherPriority.Input);
        return _confirmation.Task;
    }

    private void CloseConfirmation(bool result)
    {
        Overlay.Visibility = Visibility.Collapsed;
        MainLayer.IsEnabled = true;
        Focus();
        var pending = _confirmation;
        _confirmation = null;
        pending?.TrySetResult(result);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => CloseConfirmation(false);

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => CloseConfirmation(true);

    public void ShowMessage(string title, string message, bool isError) =>
        MessageBox.Show(this, message, title, MessageBoxButton.OK,
            isError ? MessageBoxImage.Error : MessageBoxImage.Information);

    public string? PickFolder(string? initialFolder)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder to load (its subfolders are included)",
            Multiselect = false,
        };
        if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
            dialog.InitialDirectory = initialFolder;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private const string PlaylistOpenFilter =
        "Playlists (*.afpl;*.m3u;*.m3u8)|*.afpl;*.m3u;*.m3u8|Audiofile Player playlist (*.afpl)|*.afpl|M3U playlist (*.m3u;*.m3u8)|*.m3u;*.m3u8|All files (*.*)|*.*";

    public string? PickPlaylistToOpen(string? initialFolder)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a playlist",
            Filter = PlaylistOpenFilter,
            CheckFileExists = true,
        };
        if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
            dialog.InitialDirectory = initialFolder;
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public string? PickPlaylistToSave(string? initialFolder, string suggestedName)
    {
        bool m3u = Path.GetExtension(suggestedName).ToLowerInvariant() is ".m3u" or ".m3u8";
        var dialog = new SaveFileDialog
        {
            Title = "Save the tracks as a playlist",
            Filter = "Audiofile Player playlist (*.afpl)|*.afpl|M3U playlist, UTF-8 (*.m3u8)|*.m3u8|M3U playlist (*.m3u)|*.m3u",
            FilterIndex = !m3u ? 1 : Path.GetExtension(suggestedName).Equals(".m3u8", StringComparison.OrdinalIgnoreCase) ? 2 : 3,
            FileName = suggestedName,
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
            dialog.InitialDirectory = initialFolder;
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    // ------------------------------------------------------------------ about card

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        AboutIcon.Source ??= LoadLargestIconFrame();
        MainLayer.IsEnabled = false;
        AboutOverlay.Visibility = Visibility.Visible;
        FadeIn(AboutOverlay, 1.0, 160);
        Dispatcher.BeginInvoke(new Action(() => AboutCloseButton.Focus()), DispatcherPriority.Input);
    }

    private void CloseAbout()
    {
        AboutOverlay.Visibility = Visibility.Collapsed;
        MainLayer.IsEnabled = true;
        Focus();
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (!_updateManager.IsInstalled)
        {
            MessageBox.Show(this, "Updates are only available in the installed app.", "Update Check", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var newVersion = await _updateManager.CheckForUpdatesAsync();
            if (newVersion == null)
            {
                MessageBox.Show(this, "No updates available.", "Update Check", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(this,
                $"A new version ({newVersion.TargetFullRelease.Version}) is available. Do you want to download and install it now?",
                "Update Available", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;

            await _updateManager.DownloadUpdatesAsync(newVersion);

            // Install and restart once the window has closed the normal way, saving the settings
            _updateManager.WaitExitThenApplyUpdates(newVersion);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Update failed: {ex.Message}", "Update Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AboutClose_Click(object sender, RoutedEventArgs e) => CloseAbout();

    private void AboutShortcuts_Click(object sender, RoutedEventArgs e)
    {
        CloseAbout();
        OpenShortcuts();
    }

    private void AboutOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseAbout();

    // Clicks on the card itself must not reach the overlay behind it.
    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // No browser available: nothing useful to do.
        }
        e.Handled = true;
    }

    /// <summary>The 256 px frame of app.ico; a plain Image would pick the first (16 px) frame and blur it.</summary>
    private static ImageSource? LoadLargestIconFrame()
    {
        try
        {
            var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/app.ico"),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.MaxBy(f => f.PixelWidth);
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ keyboard shortcuts card

    private void OpenShortcuts()
    {
        MainLayer.IsEnabled = false;
        ShortcutsOverlay.Visibility = Visibility.Visible;
        FadeIn(ShortcutsOverlay, 1.0, 160);
        Dispatcher.BeginInvoke(new Action(() => ShortcutsCloseButton.Focus()), DispatcherPriority.Input);
    }

    private void CloseShortcuts()
    {
        ShortcutsOverlay.Visibility = Visibility.Collapsed;
        MainLayer.IsEnabled = true;
        Focus();
    }

    private void ShortcutsClose_Click(object sender, RoutedEventArgs e) => CloseShortcuts();

    private void ShortcutsOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseShortcuts();

    // ------------------------------------------------------------------ search card

    private const int MaxSearchResults = 100;

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        SearchBox.Text = "";
        RunSearch();
        MainLayer.IsEnabled = false;
        SearchOverlay.Visibility = Visibility.Visible;
        FadeIn(SearchOverlay, 1.0, 160);
        Dispatcher.BeginInvoke(new Action(() => SearchBox.Focus()), DispatcherPriority.Input);
    }

    private void CloseSearch()
    {
        SearchOverlay.Visibility = Visibility.Collapsed;
        MainLayer.IsEnabled = true;
        Focus();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RunSearch();

    private void RunSearch()
    {
        string? selected = (SearchList.SelectedItem as TrackSummary)?.FilePath;
        var results = _vm.SearchTracks(SearchBox.Text, MaxSearchResults);

        SearchList.ItemsSource = results;
        SearchList.SelectedItem = results.FirstOrDefault(t => t.FilePath == selected) ?? results.FirstOrDefault();
        if (SearchList.SelectedItem != null) SearchList.ScrollIntoView(SearchList.SelectedItem);

        string count = !_vm.HasTracks ? "No tracks loaded"
            : results.Count == 0 ? "No matches"
            : results.Count == MaxSearchResults ? $"First {MaxSearchResults} tracks - type more to narrow it down"
            : results.Count == 1 ? "1 track"
            : $"{results.Count} tracks";
        SearchHint.Text = _vm.IsSearchIndexReady ? count : count + " (still reading tags, some may be missing)";
    }

    private void MoveSearchSelection(int delta)
    {
        if (SearchList.Items.Count == 0) return;
        SearchList.SelectedIndex = Math.Clamp(SearchList.SelectedIndex + delta, 0, SearchList.Items.Count - 1);
        SearchList.ScrollIntoView(SearchList.SelectedItem);
    }

    private void PlaySearchSelection()
    {
        if (SearchList.SelectedItem is not TrackSummary track) return;
        CloseSearch();
        _vm.PlayTrack(track.FilePath);
    }

    private void SearchPlay_Click(object sender, RoutedEventArgs e) => PlaySearchSelection();

    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void SearchOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseSearch();

    // Double-clicking a row plays it; the scrollbar and empty space must not.
    private void SearchList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(SearchList, (DependencyObject)e.OriginalSource) is ListBoxItem)
            PlaySearchSelection();
    }

    /// <summary>These keys drive the list from anywhere in the card; anything else is typed into the search box.</summary>
    private void HandleSearchKey(KeyEventArgs e)
    {
        if (e.Key != Key.Tab && SearchList.IsKeyboardFocusWithin) SearchBox.Focus();     // a row was clicked

        switch (e.Key)
        {
            case Key.Escape: CloseSearch(); break;
            case Key.Enter: PlaySearchSelection(); break;
            case Key.Down: MoveSearchSelection(1); break;
            case Key.Up: MoveSearchSelection(-1); break;
            case Key.PageDown: MoveSearchSelection(8); break;
            case Key.PageUp: MoveSearchSelection(-8); break;
            default: return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ favorites card

    private void FavoritesButton_Click(object sender, RoutedEventArgs e) => OpenFavorites();

    private void OpenFavorites()
    {
        LoadFavorites(selectPath: _vm.IsFavorite ? _vm.FolderText : null);
        MainLayer.IsEnabled = false;
        FavoritesOverlay.Visibility = Visibility.Visible;
        FadeIn(FavoritesOverlay, 1.0, 160);
        Dispatcher.BeginInvoke(new Action(FocusFavoriteRow), DispatcherPriority.Input);
    }

    private void CloseFavorites()
    {
        FavoritesOverlay.Visibility = Visibility.Collapsed;
        MainLayer.IsEnabled = true;
        Focus();
    }

    /// <summary>Fills the list and selects <paramref name="selectPath"/>, or else the first folder that can be opened.</summary>
    private void LoadFavorites(string? selectPath)
    {
        var favorites = _vm.GetFavorites();
        FavoritesList.ItemsSource = favorites;
        FavoritesList.SelectedItem =
            favorites.FirstOrDefault(f => string.Equals(f.Path, selectPath, StringComparison.OrdinalIgnoreCase))
            ?? favorites.FirstOrDefault(f => f.IsAvailable)
            ?? favorites.FirstOrDefault();
        if (FavoritesList.SelectedItem != null) FavoritesList.ScrollIntoView(FavoritesList.SelectedItem);

        int missing = favorites.Count(f => !f.IsAvailable);
        FavoritesHint.Text = favorites.Count == 0
            ? "No favorites yet. Open a folder and click the star before its name to add it here."
            : (favorites.Count == 1 ? "1 folder" : $"{favorites.Count} folders")
              + (missing > 0 ? $" ({missing} not available right now, shown dimmed)" : "");
        UpdateFavoritesOpenButton();
    }

    private void FocusFavoriteRow()
    {
        if (FavoritesList.SelectedItem != null
            && FavoritesList.ItemContainerGenerator.ContainerFromItem(FavoritesList.SelectedItem) is ListBoxItem row)
            row.Focus();
        else
            FavoritesList.Focus();
    }

    private void UpdateFavoritesOpenButton() =>
        FavoritesOpenButton.IsEnabled = FavoritesList.SelectedItem is FavoriteFolder { IsAvailable: true } && !_vm.IsBusy;

    private async void OpenFavoriteSelection()
    {
        // Check again: a drive can have been unplugged while the card was open.
        if (FavoritesList.SelectedItem is not FavoriteFolder favorite || _vm.IsBusy) return;
        if (!Directory.Exists(favorite.Path))
        {
            LoadFavorites(favorite.Path);
            return;
        }
        CloseFavorites();
        await _vm.OpenFavoriteAsync(favorite.Path);
    }

    private void RemoveFavorite(FavoriteFolder favorite)
    {
        int index = FavoritesList.Items.IndexOf(favorite);
        _vm.RemoveFavorite(favorite.Path);
        LoadFavorites(selectPath: null);
        if (FavoritesList.Items.Count > 0)
            FavoritesList.SelectedIndex = Math.Clamp(index, 0, FavoritesList.Items.Count - 1);
        UpdateFavoritesOpenButton();
        Dispatcher.BeginInvoke(new Action(FocusFavoriteRow), DispatcherPriority.Input);
    }

    private void FavoriteRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FavoriteFolder favorite) RemoveFavorite(favorite);
    }

    private void FavoritesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateFavoritesOpenButton();

    private void FavoritesOpen_Click(object sender, RoutedEventArgs e) => OpenFavoriteSelection();

    private void FavoritesClose_Click(object sender, RoutedEventArgs e) => CloseFavorites();

    private void FavoritesOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseFavorites();

    // Double-clicking a row opens it; the remove button, scrollbar and empty space must not.
    private void FavoritesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(FavoritesList, source) is ListBoxItem
            && FindAncestor<Button>(source) == null)
            OpenFavoriteSelection();
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        return element as T;
    }

    private void HandleFavoritesKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseFavorites();
                break;
            case Key.Enter when FavoritesList.IsKeyboardFocusWithin || Keyboard.FocusedElement == FavoritesList:
                OpenFavoriteSelection();
                break;
            case Key.Delete when FavoritesList.SelectedItem is FavoriteFolder favorite:
                RemoveFavorite(favorite);
                break;
            default:
                return;     // arrows, Tab and Enter on a focused button work as usual
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ drag and drop, "Open with"

    private const string PlaylistGlyph = "";     // bulleted list
    private const string TrackGlyph = "", FolderGlyph = "";

    private string? _dragPath;      // what the current drag would open, or null if it can't be dropped here
    private IReadOnlyList<string> _dragAddable = [];   // what Shift+drop would add: the dragged folders and music files
    private bool? _dragShift;       // Shift state the hint was last drawn for
    private bool _dragInside;

    /// <summary>The path a drag carries: the first playable audio file if there is one, otherwise the first existing file or folder.</summary>
    private static string? GetDroppedPath(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return null;
        return paths.FirstOrDefault(p => MusicPlayer.IsSupportedFile(p) && File.Exists(p))
               ?? paths.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
    }

    /// <summary>The dragged folders and music files, in the order dragged; Shift+drop adds these to the list.</summary>
    private static IReadOnlyList<string> GetAddablePaths(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths.Where(p => Directory.Exists(p) || (MusicPlayer.IsSupportedFile(p) && File.Exists(p))).ToList()
            : [];

    private static bool IsShiftDown(DragEventArgs e) => (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;

    /// <summary>Not while a card is open (the main layer is disabled then) or a folder is still loading.</summary>
    private bool CanAcceptDrop => MainLayer.IsEnabled && !_vm.IsBusy;

    private void OnPreviewDragEnter(object sender, DragEventArgs e)
    {
        _dragInside = true;
        _dragPath = CanAcceptDrop ? GetDroppedPath(e) : null;
        _dragAddable = CanAcceptDrop ? GetAddablePaths(e) : [];
        _dragShift = null;
        OnPreviewDragOver(sender, e);
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        // Shift can be pressed or released during the drag: redraw the hint when it changes.
        bool shift = IsShiftDown(e);
        if (_dragShift != shift)
        {
            _dragShift = shift;
            if (shift && _dragAddable.Count > 0) ShowAddHint(_dragAddable);
            else ShowDropHint(_dragPath);
        }

        // Always Copy, never Move: Explorer treats Shift as "move", and must not delete what was dragged.
        bool accepted = shift && _dragAddable.Count > 0 || !shift && _dragPath != null;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPreviewDragLeave(object sender, DragEventArgs e)
    {
        // Moving from one element to another inside the window raises DragLeave and then DragEnter,
        // so only hide the hint if no DragEnter followed.
        _dragInside = false;
        Dispatcher.BeginInvoke(() => { if (!_dragInside) HideDropHint(); }, DispatcherPriority.Background);
    }

    private async void OnPreviewDrop(object sender, DragEventArgs e)
    {
        _dragInside = false;
        HideDropHint();
        e.Handled = true;

        if (!CanAcceptDrop) return;
        if (IsShiftDown(e))
        {
            IReadOnlyList<string> paths = GetAddablePaths(e);
            if (paths.Count == 0) return;
            Activate();
            await _vm.AddAndPlayAsync(paths);
            return;
        }

        string? path = GetDroppedPath(e);
        if (path == null) return;
        Activate();
        await _vm.OpenPathAsync(path);
    }

    private void ShowDropHint(string? path)
    {
        if (path == null)
        {
            HideDropHint();
            return;
        }

        bool folder = Directory.Exists(path);
        bool playable = !folder && MusicPlayer.IsSupportedFile(path);
        bool playlist = !folder && MusicPlayer.IsPlaylistFile(path);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        DropGlyph.Text = playable ? TrackGlyph : playlist ? PlaylistGlyph : FolderGlyph;
        DropTitle.Text = folder ? "Open this folder" : playable ? "Play this track" : playlist ? "Open this playlist" : "Open the folder it's in";
        DropDetail.Text = folder ? path
            : playlist ? name + " - tracks that can't be found are skipped"
            : playable ? name + " - its folder becomes the playlist"
            : name + " is not a file the player can play, so nothing starts playing";
        DropTip.Text = _dragAddable.Count > 0 && _vm.HasTracks ? "Hold Shift to add it to the current list and play it" : "";
        DropTip.Visibility = DropTip.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RevealDropOverlay();
    }

    private void ShowAddHint(IReadOnlyList<string> paths)
    {
        bool folders = paths.Any(Directory.Exists);
        string first = Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]));
        DropGlyph.Text = "";     // plus
        DropTitle.Text = paths.Count > 1 ? "Add these and play them"
            : folders ? "Add this folder and play it"
            : "Add this track and play it";
        DropDetail.Text = (paths.Count > 1 ? $"{first} and {paths.Count - 1} more" : first)
            + (_vm.HasTracks ? " - added to the current list, starting now" : " - starting now");
        DropTip.Text = _vm.IsPlaylist ? "The playlist file changes only if you save it" : "";
        DropTip.Visibility = DropTip.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RevealDropOverlay();
    }

    private void RevealDropOverlay()
    {
        if (DropOverlay.Visibility != Visibility.Visible)
        {
            DropOverlay.Visibility = Visibility.Visible;
            FadeIn(DropOverlay, 1.0, 120);
        }
    }

    private void HideDropHint() => DropOverlay.Visibility = Visibility.Collapsed;

    /// <summary>
    /// A path handed over by a later launch of the app (for example "Open with" while the player is already running).
    /// Open cards are closed first, so a pending "delete" can never apply to the newly opened track.
    /// </summary>
    public async void OpenFromOtherInstance(string path)
    {
        BringToFront();
        if (_confirmation != null) CloseConfirmation(false);
        CloseCards();
        await _vm.OpenPathAsync(path);
    }

    private void CloseCards()
    {
        if (AboutOverlay.Visibility == Visibility.Visible) CloseAbout();
        if (ShortcutsOverlay.Visibility == Visibility.Visible) CloseShortcuts();
        if (SearchOverlay.Visibility == Visibility.Visible) CloseSearch();
        if (FavoritesOverlay.Visibility == Visibility.Visible) CloseFavorites();
    }

    // ------------------------------------------------------------------ window events

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_confirmation != null || AboutOverlay.Visibility == Visibility.Visible
            || ShortcutsOverlay.Visibility == Visibility.Visible)
        {
            bool closeShortcuts = ShortcutsOverlay.Visibility == Visibility.Visible && e.Key == Key.F1;
            if (e.Key != Key.Escape && !closeShortcuts) return;      // no shortcuts underneath a card
            if (_confirmation != null) CloseConfirmation(false);
            else if (ShortcutsOverlay.Visibility == Visibility.Visible) CloseShortcuts();
            else CloseAbout();
            e.Handled = true;
        }
        else if (SearchOverlay.Visibility == Visibility.Visible)
        {
            HandleSearchKey(e);
        }
        else if (FavoritesOverlay.Visibility == Visibility.Visible)
        {
            HandleFavoritesKey(e);
        }
        else
        {
            HandleShortcut(e);
        }
    }

    /// <summary>
    /// The player's shortcuts. They are handled here, before the focused control sees them, so Space always means
    /// play/pause (not "click the button you just used") and the arrows work wherever the focus is.
    /// With the media overlay (SMTC) active, Windows delivers the hardware media keys through it instead,
    /// so they are left alone here to avoid acting on one key press twice.
    /// </summary>
    private void HandleShortcut(KeyEventArgs e)
    {
        const double SeekStep = 5, VolumeStep = 5;

        switch (e.Key, Keyboard.Modifiers)
        {
            case (Key.Space, ModifierKeys.None) when !e.IsRepeat:
            case (Key.MediaPlayPause, ModifierKeys.None) when !e.IsRepeat && _mediaSession == null:
                Run(_vm.PlayPauseCommand);
                break;
            case (Key.Right, ModifierKeys.Control) when !e.IsRepeat:
            case (Key.MediaNextTrack, ModifierKeys.None) when !e.IsRepeat && _mediaSession == null:
                Run(_vm.NextCommand);
                break;
            case (Key.Left, ModifierKeys.Control) when !e.IsRepeat:
            case (Key.MediaPreviousTrack, ModifierKeys.None) when !e.IsRepeat && _mediaSession == null:
                Run(_vm.PreviousCommand);
                break;
            case (Key.Right, ModifierKeys.None):
                _vm.SeekBy(SeekStep);
                break;
            case (Key.Left, ModifierKeys.None):
                _vm.SeekBy(-SeekStep);
                break;
            case (Key.Up, ModifierKeys.None):
                _vm.Volume = Math.Min(100, _vm.Volume + VolumeStep);
                break;
            case (Key.Down, ModifierKeys.None):
                _vm.Volume = Math.Max(0, _vm.Volume - VolumeStep);
                break;
            case (Key.S, ModifierKeys.None) when !e.IsRepeat:
                _vm.Shuffle = !_vm.Shuffle;
                break;
            case (Key.F, ModifierKeys.Control) when !e.IsRepeat:
                OpenSearch();
                break;
            case (Key.D, ModifierKeys.Control) when !e.IsRepeat:
                OpenFavorites();
                break;
            case (Key.P, ModifierKeys.Control) when !e.IsRepeat:
                Run(_vm.OpenPlaylistCommand);
                break;
            case (Key.S, ModifierKeys.Control) when !e.IsRepeat:
                Run(_vm.SavePlaylistCommand);
                break;
            case (Key.F1, ModifierKeys.None) when !e.IsRepeat:
                OpenShortcuts();
                break;
            default:
                return;
        }
        e.Handled = true;

        static void Run(ICommand command)
        {
            if (command.CanExecute(null)) command.Execute(null);
        }
    }

    private bool _playlistSaveOffered;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        // Deleted tracks from a playlist file: ask once whether to save it, then close for real.
        if (_vm.IsPlaylistModified && !_playlistSaveOffered)
        {
            e.Cancel = true;
            _playlistSaveOffered = true;
            if (_confirmation != null) CloseConfirmation(false);
            CloseCards();
            BringToFront();
            await _vm.OfferToSavePlaylistAsync();
            await Dispatcher.BeginInvoke(Close, DispatcherPriority.Background);   // not from inside Closing
            return;
        }

        _confirmation?.TrySetResult(false);
        _mediaSession?.Dispose();
        _notifier.Clear();
        _vm.Dispose();
    }
}
