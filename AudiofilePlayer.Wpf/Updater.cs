using Velopack;
using Velopack.Sources;

namespace AudiofilePlayer.Wpf;

/// <summary>
/// The only place that checks, downloads and installs updates, so the background check at startup and
/// "Check for updates" on the About card can't get in each other's way: they share one download, and the
/// installer is started once, after the window has closed. Call it from the UI thread only.
/// </summary>
internal static class Updater
{
    private static UpdateManager? _manager;
    private static Task<VelopackAsset?> _download = Task.FromResult<VelopackAsset?>(null);
    private static bool _restartAfterInstall;

    /// <summary>False when run from Visual Studio or a build folder: there is nothing to update then.</summary>
    public static bool IsAvailable => _manager != null;

    /// <summary>Starts checking and downloading without waiting. Call after VelopackApp.Build().Run().</summary>
    public static void Start(string releasesUrl)
    {
        var manager = new UpdateManager(new GithubSource(releasesUrl, accessToken: null, prerelease: false));
        if (!manager.IsInstalled) return;

        _manager = manager;
        _ = DownloadLatestAsync();      // a failure (offline, GitHub unreachable) is ignored here: the next start tries again
    }

    /// <summary>
    /// Downloads the newest version and returns it, or null if there is none. Joins a download that is already
    /// running. Throws if GitHub can't be reached or the download fails.
    /// </summary>
    public static Task<VelopackAsset?> DownloadLatestAsync()
    {
        if (_manager is not { } manager) return Task.FromResult<VelopackAsset?>(null);

        if (_download.IsCompleted)
        {
            _download = Task.Run(async () =>
            {
                if (await manager.CheckForUpdatesAsync() is not { } update) return null;
                await manager.DownloadUpdatesAsync(update);      // returns right away if it was downloaded before
                return update.TargetFullRelease;
            });
        }
        return _download;
    }

    /// <summary>Makes <see cref="InstallOnExit"/> start the player again after installing. The caller closes the window.</summary>
    public static void RestartAfterInstall() => _restartAfterInstall = true;

    /// <summary>
    /// Call when the app has closed. Hands a finished download to Velopack's installer, which waits for this process to exit.
    /// Not while another player is open, because the installer would close it: the last one to close installs,
    /// or else Velopack does at the next start. An unfinished download starts over at the next start.
    /// </summary>
    public static void InstallOnExit()
    {
        if (_manager == null || !_download.IsCompleted || SingleInstance.IsAnotherPlayerRunning()) return;

        try
        {
            if (_manager.UpdatePendingRestart is { } downloaded)
                _manager.WaitExitThenApplyUpdates(downloaded, silent: !_restartAfterInstall, restart: _restartAfterInstall);
        }
        catch (Exception)
        {
            // Never stop the app from closing over an update
        }
    }
}
