using Microsoft.VisualBasic.FileIO;

namespace AudiofilePlayer.Core;

/// <summary>Deletes for <see cref="MusicPlayer"/>; tests replace it so they never fill the user's Recycle Bin.</summary>
internal interface IFileRemover
{
    void DeleteFile(string path, bool useRecycleBin);

    /// <summary>Deletes the folder with everything in it.</summary>
    void DeleteDirectory(string path, bool useRecycleBin);
}

internal sealed class FileRemover : IFileRemover
{
    public void DeleteFile(string path, bool useRecycleBin)
    {
        if (useRecycleBin)
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            File.Delete(path);
    }

    public void DeleteDirectory(string path, bool useRecycleBin)
    {
        if (useRecycleBin)
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            Directory.Delete(path, recursive: true);
    }
}
