using System.Text.Json;

namespace AudiofilePlayer.Core;

/// <summary>
/// Remembers the last folder and options between runs (%AppData%\AudiofilePlayer\settings.json).
/// Several players can be open at once and share the file, so it is never simply overwritten: <see cref="Update"/>
/// changes only what the caller means to change and keeps what another player saved in the meantime.
/// </summary>
public sealed class Settings
{
    public string? Folder { get; set; }

    /// <summary>The playlist file that was playing when the app closed; opened on start instead of <see cref="Folder"/>.</summary>
    public string? PlaylistFile { get; set; }
    public int Volume { get; set; } = 80;
    public bool Shuffle { get; set; }
    public bool Crossfade { get; set; }
    public int CrossfadeSeconds { get; set; } = 4;

    /// <summary>How long the sound fades out on pause and back in on resume, 0 to 5 seconds; 0 is at once.</summary>
    public int PauseFadeSeconds { get; set; }

    /// <summary>Show a Windows notification when a new track starts while the player window is in the background.</summary>
    public bool TrackNotifications { get; set; }

    /// <summary>Delete the current track right away, without asking first (folders are always confirmed).</summary>
    public bool DeleteTrackWithoutConfirmation { get; set; }

    /// <summary>Folders starred as favorites, in the order they were added. Change them with <see cref="SetFavorite"/>.</summary>
    public List<string> FavoriteFolders { get; set; } = [];

    // ------------------------------------------------------------------ favorites

    /// <summary>True if the folder is a favorite, however its path is spelled.</summary>
    public bool IsFavorite(string folder) => FavoriteIndex(folder) >= 0;

    /// <summary>Adds the folder to the favorites or removes it, and saves that at once.</summary>
    public void SetFavorite(string folder, bool favorite) => Update(s =>
    {
        int index = s.FavoriteIndex(folder);
        if (favorite && index < 0) s.FavoriteFolders.Add(NormalizeFolder(folder));
        else if (!favorite && index >= 0) s.FavoriteFolders.RemoveAt(index);
    });

    /// <summary>Picks up favorites that another player added or removed.</summary>
    public void ReloadFavorites()
    {
        try { Retry(() => { if (Read(_path) is { } latest) FavoriteFolders = latest.FavoriteFolders; }); }
        catch { /* unreadable right now: keep the ones we have */ }
    }

    private int FavoriteIndex(string folder)
    {
        string wanted = NormalizeFolder(folder);
        return FavoriteFolders.FindIndex(f => string.Equals(NormalizeFolder(f), wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeFolder(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch { return path; }
    }

    // ------------------------------------------------------------------ the file

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private string _path = FilePathIn("AudiofilePlayer");

    private static string FilePathIn(string appFolder) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), appFolder, "settings.json");

    /// <summary>Loads the settings; defaults if there are none yet or they are unreadable. Never throws.</summary>
    public static Settings Load() =>
        // The second path is where they were kept when the app was called MP3 Player; read until the first save.
        Load(FilePathIn("AudiofilePlayer"), FilePathIn("Mp3Player"));

    internal static Settings Load(string path, string? legacyPath = null)
    {
        Settings? settings = null;
        try
        {
            Retry(() => settings = Read(path) ?? (legacyPath == null ? null : Read(legacyPath)));
        }
        catch
        {
            // Corrupt or unreadable settings: fall back to defaults.
        }
        settings ??= new Settings();
        settings._path = path;
        return settings;
    }

    /// <summary>
    /// Makes a change here and in the file. The file is read again first, so everything the change does not touch
    /// stays as another player may have saved it; its favorites are picked up here too. Errors are ignored: not
    /// being able to save settings is not worth bothering the user about.
    /// </summary>
    /// <param name="change">Applied to this object and to what is in the file, so it can run more than once.</param>
    public void Update(Action<Settings> change)
    {
        change(this);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            Retry(() =>
            {
                using FileStream onlyOneAtATime = new(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);

                Settings latest;
                try { latest = Read(_path) ?? this; }
                catch (JsonException) { latest = this; }       // damaged: what we have in memory is the best copy
                if (!ReferenceEquals(latest, this)) change(latest);

                // Replaced in one step, so a crash or a full disk never leaves half a file.
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(latest, Indented));
                File.Move(temp, _path, overwrite: true);
                FavoriteFolders = latest.FavoriteFolders;
            });
        }
        catch
        {
            // See above.
        }
    }

    /// <summary>What is in the file, with every value in its valid range; null if there is no file.</summary>
    private static Settings? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new Settings();
        s.Volume = Math.Clamp(s.Volume, 0, 100);
        s.CrossfadeSeconds = Math.Clamp(s.CrossfadeSeconds, 1, 18);
        s.PauseFadeSeconds = Math.Clamp(s.PauseFadeSeconds, 0, 5);
        s.FavoriteFolders ??= [];
        return s;
    }

    /// <summary>Tries again for up to two seconds while another player (or a virus scanner) has the file open.</summary>
    private static void Retry(Action action)
    {
        long giveUpAt = Environment.TickCount64 + 2000;
        while (true)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(10);
            }
        }
    }
}
