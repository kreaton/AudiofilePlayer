namespace AudiofilePlayer.Tests;

/// <summary>A new empty folder for one test, deleted afterwards.</summary>
public sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("AudiofilePlayer.Tests.").FullName;

    public string PathOf(string relative) => Path.Combine(Root, relative);

    /// <summary>Creates an empty file (and its folder); the playlist code only looks at names and existence.</summary>
    public string AddFile(string relative)
    {
        string path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
