using System.Windows.Input;
using AudiofilePlayer.Core;

namespace AudiofilePlayer.Wpf;

/// <summary>Asks the user to confirm something, and pauses the music for it so nothing advances underneath the question.</summary>
internal sealed class Prompts(MusicPlayer player, IDialogService dialogs)
{
    private int _open;      // a new prompt can replace one whose caller has not finished yet

    /// <summary>
    /// A confirmation is open. The window blocks its own buttons then, but the media keys, the media overlay and the
    /// taskbar buttons still reach the commands, and must not change the track the user is being asked about.
    /// </summary>
    public bool IsOpen => _open > 0;

    /// <summary>Pauses before a prompt; returns whether it was playing, for <see cref="Resume"/>.</summary>
    public bool Pause()
    {
        bool wasPlaying = player.State == PlayerState.Playing;
        if (wasPlaying) player.Pause();
        return wasPlaying;
    }

    /// <summary>Plays on after a prompt was cancelled, unless another prompt has replaced it.</summary>
    public void Resume(bool wasPlaying)
    {
        if (wasPlaying && !IsOpen) player.Play();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string detail, string confirmText, string cancelText = "Cancel")
    {
        _open++;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await dialogs.ConfirmAsync(title, message, detail, confirmText, cancelText);
        }
        finally
        {
            _open--;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
