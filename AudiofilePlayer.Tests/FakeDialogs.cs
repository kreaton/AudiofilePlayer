using AudiofilePlayer.Wpf;

namespace AudiofilePlayer.Tests;

/// <summary>Answers every dialog the way the test says, and notes what the user was asked and told.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public string? Folder { get; set; }
    public string? PlaylistToOpen { get; set; }
    public string? PlaylistToSave { get; set; }

    /// <summary>What the user answers to a confirmation. Not completed yet: the card is still open.</summary>
    public Task<bool> Answer { get; set; } = Task.FromResult(false);

    public List<string> Asked { get; } = [];
    public List<(string Message, bool IsError)> Told { get; } = [];

    /// <summary>The folder a dialog started in, and the file name it suggested.</summary>
    public string? InitialFolder { get; private set; }
    public string? SuggestedName { get; private set; }

    public Task<bool> ConfirmAsync(string title, string message, string detail, string confirmText, string cancelText)
    {
        Asked.Add(title);
        return Answer;
    }

    public void ShowMessage(string title, string message, bool isError) => Told.Add((message, isError));

    public string? PickFolder(string? initialFolder)
    {
        InitialFolder = initialFolder;
        return Folder;
    }

    public string? PickPlaylistToOpen(string? initialFolder)
    {
        InitialFolder = initialFolder;
        return PlaylistToOpen;
    }

    public string? PickPlaylistToSave(string? initialFolder, string suggestedName)
    {
        InitialFolder = initialFolder;
        SuggestedName = suggestedName;
        return PlaylistToSave;
    }
}
