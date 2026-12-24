using System.Windows.Input;

namespace AudiofilePlayer.Wpf;

/// <summary>What the view-model needs from the window, so it never touches a control directly.</summary>
internal interface IDialogService
{
    /// <summary>Shows an in-window confirmation card; completes with true if the user confirmed.</summary>
    Task<bool> ConfirmAsync(string title, string message, string detail, string confirmText, string cancelText = "Cancel");

    void ShowMessage(string title, string message, bool isError);

    /// <summary>Returns the chosen folder, or null if the user cancelled.</summary>
    string? PickFolder(string? initialFolder);

    /// <summary>Returns the playlist file (.afpl, .m3u, .m3u8) to open, or null if the user cancelled.</summary>
    string? PickPlaylistToOpen(string? initialFolder);

    /// <summary>Returns where to save a playlist (the chosen type's extension included), or null if the user cancelled.</summary>
    string? PickPlaylistToSave(string? initialFolder, string suggestedName);
}

internal sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => _execute();
}

/// <summary>Name, version and credits shown on the About card and in the status bar.</summary>
internal static class AppInfo
{
    public const string Name = "Audiofile Player";

    /// <summary>Public GitHub repo whose releases BuildRelease.ps1 uploads to.</summary>
    public const string RepoUrl = "https://github.com/kreaton/AudiofilePlayer";

    /// <summary>"1.1.0", from the &lt;Version&gt; in the project file.</summary>
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{v.Build}"
        : "";
}
