using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using Velopack;
using Velopack.Sources;

namespace AudiofilePlayer.Wpf.Cards;

/// <summary>Version, credits, links and "Check for updates".</summary>
internal partial class AboutCard : Card
{
    private readonly Action _showShortcuts;

    public AboutCard(Action showShortcuts)
    {
        InitializeComponent();
        _showShortcuts = showShortcuts;
        AppIcon.Source = LoadLargestIconFrame();
        NameText.Text = AppInfo.Name;
        VersionText.Text = "Version " + AppInfo.Version;
    }

    public override void SetInitialFocus() => CloseButton.Focus();

    private void Shortcuts_Click(object sender, RoutedEventArgs e) => _showShortcuts();

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        // The card can be closed while this is waiting for GitHub, so it holds on to the window.
        if (Window.GetWindow(this) is not { } window) return;
        try
        {
            var updateManager = new UpdateManager(new GithubSource(AppInfo.RepoUrl, accessToken: null, prerelease: false));
            if (!updateManager.IsInstalled)
            {
                MessageBox.Show(window, "Updates are only available in the installed app.", "Update Check", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var newVersion = await updateManager.CheckForUpdatesAsync();
            if (newVersion == null)
            {
                MessageBox.Show(window, "No updates available.", "Update Check", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(window,
                $"A new version ({newVersion.TargetFullRelease.Version}) is available. Do you want to download and install it now?",
                "Update Available", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;

            await updateManager.DownloadUpdatesAsync(newVersion);

            // Install and restart once the window has closed the normal way, saving the settings
            updateManager.WaitExitThenApplyUpdates(newVersion);
            window.Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(window, $"Update failed: {ex.Message}", "Update Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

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
}
