using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using AudiofilePlayer.Core;
using AudiofilePlayer.Wpf.Cards;

namespace AudiofilePlayer.Wpf;

/// <summary>
/// View code only: window plumbing, drag and drop, keyboard shortcuts and the accent color. The in-window cards are in the Cards folder.
/// All player logic lives in <see cref="PlayerViewModel"/>, <see cref="LibraryLoader"/> and AudiofilePlayer.Core.
/// </summary>
internal partial class MainWindow : Window, IDialogService
{
    private readonly PlayerViewModel _vm;
    private readonly TrackNotifier _notifier;
    private MediaSession? _mediaSession;

    private static readonly DependencyProperty IsNarrowProperty =
        DependencyProperty.Register(nameof(IsNarrow), typeof(bool), typeof(MainWindow));

    /// <summary>The top bar has no room for the text on every button.</summary>
    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        private set => SetValue(IsNarrowProperty, value);
    }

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
        SizeChanged += (_, e) => IsNarrow = e.NewSize.Width < 1080;

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewDragEnter += OnPreviewDragEnter;
        PreviewDragOver += OnPreviewDragOver;
        PreviewDragLeave += OnPreviewDragLeave;
        PreviewDrop += OnPreviewDrop;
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
                ViewEffects.FadeIn(CoverCard, 1.0, 350);
                ViewEffects.FadeIn(BackdropImage, 0.42, 700);
                break;
        }
    }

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
        var card = new ConfirmCard(title, message, detail, confirmText, cancelText);
        Cards.Show(card);
        return card.Result;
    }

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

    // ------------------------------------------------------------------ cards

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void FavoritesButton_Click(object sender, RoutedEventArgs e) => OpenFavorites();

    private void AboutButton_Click(object sender, RoutedEventArgs e) => Cards.Show(new AboutCard(OpenShortcuts));

    private void OpenSearch() => Cards.Show(new SearchCard(_vm));

    private void OpenFavorites() => Cards.Show(new FavoritesCard(_vm));

    private void OpenShortcuts() => Cards.Show(new ShortcutsCard());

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

    /// <summary>Not while a card is open or a folder is still loading.</summary>
    private bool CanAcceptDrop => !Cards.IsOpen && !_vm.IsBusy;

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
            ViewEffects.FadeIn(DropOverlay, 1.0, 120);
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
        Cards.Close();
        await _vm.OpenPathAsync(path);
    }

    // ------------------------------------------------------------------ window events

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Cards.Current is { } card) card.HandleKey(e);      // no shortcuts underneath a card
        else if (!PauseFadeBox.IsDropDownOpen) HandleShortcut(e);     // the open list needs the arrows, Enter and Esc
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
            Cards.Close();
            BringToFront();
            await _vm.OfferToSavePlaylistAsync();
            await Dispatcher.BeginInvoke(Close, DispatcherPriority.Background);   // not from inside Closing
            return;
        }

        Cards.Close();
        _mediaSession?.Dispose();
        _notifier.Clear();
        _vm.Dispose();
    }
}
