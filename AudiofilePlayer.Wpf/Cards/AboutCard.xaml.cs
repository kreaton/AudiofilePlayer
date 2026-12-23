using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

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

        if (!Updater.IsAvailable)
        {
            MessageBox.Show(window, "Updates are only available in the installed app.", "Update Check", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Checking…";
        try
        {
            if (await Updater.DownloadLatestAsync() is not { } update)
            {
                MessageBox.Show(window, "No updates available.", "Update Check", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (SingleInstance.IsAnotherPlayerRunning())
            {
                MessageBox.Show(window,
                    $"Version {update.Version} is ready. It installs when you close all open players.",
                    "Update Available", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(window,
                $"Version {update.Version} is ready. Do you want to restart the player and install it now?\n\nIf you choose No, it installs when you close the player.",
                "Update Available", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;

            // Installs once the window has closed the normal way, saving the settings
            Updater.RestartAfterInstall();
            window.Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(window, $"Update failed: {ex.Message}", "Update Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateButton.Content = "Check for updates";
            UpdateButton.IsEnabled = true;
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
