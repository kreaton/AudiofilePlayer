using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudiofilePlayer.Core;

/// <summary>What reading a playlist file found.</summary>
/// <param name="Tracks">The tracks that exist and can be played, in the playlist's order, without duplicates.</param>
/// <param name="MissingCount">Entries whose file does not exist (deleted, moved, or on a drive that is not connected).</param>
/// <param name="UnsupportedCount">Entries that are not audio files the player plays, or are web addresses.</param>
public sealed record PlaylistFileContents(IReadOnlyList<string> Tracks, int MissingCount, int UnsupportedCount);

/// <summary>
/// Reads and writes playlist files.
/// <list type="bullet">
/// <item><b>.m3u / .m3u8</b>: one path per line, "#" lines are comments (#EXTM3U / #EXTINF). Written as UTF-8 with
/// paths relative to the playlist where possible, which every common player understands.</item>
/// <item><b>.afpl</b>: Audiofile Player's own JSON format. It stores each track both relative to the playlist and as a
/// full path, so the list still works when the playlist file and the music are moved together, or when only the
/// playlist file is moved.</item>
/// </list>
/// Missing tracks are ignored when reading; they never make the read fail.
/// </summary>
public static class PlaylistFile
{
    public const string NativeExtension = ".afpl";

    /// <summary>The playlist file types that can be opened (".afpl", ".m3u", ".m3u8").</summary>
    public static readonly IReadOnlyList<string> Extensions = [NativeExtension, ".m3u", ".m3u8"];

    /// <summary>True if the path has a playlist file extension.</summary>
    public static bool IsPlaylistFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool IsNative(string path) =>
        string.Equals(Path.GetExtension(path), NativeExtension, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ reading

    /// <summary>Reads a playlist file (can run on a worker thread). Throws if the file itself cannot be read or parsed.</summary>
    public static PlaylistFileContents Read(string playlistPath)
    {
        string full = Path.GetFullPath(playlistPath);
        string baseDir = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;

        IEnumerable<IReadOnlyList<string>> entries = IsNative(full) ? ReadNative(full) : ReadM3u(full);

        var tracks = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int missing = 0, unsupported = 0;

        // Each entry lists the ways to find one track, best guess first; the first one that exists wins.
        foreach (IReadOnlyList<string> candidates in entries)
        {
            string? found = null;
            bool anySupported = false;
            foreach (string raw in candidates)
            {
                string? path = Resolve(raw, baseDir);
                if (path == null || !Playlist.IsTrackFile(path)) continue;
                anySupported = true;
                if (File.Exists(path)) { found = path; break; }
            }

            if (found != null)
            {
                if (seen.Add(found)) tracks.Add(found);
            }
            else if (anySupported) missing++;
            else unsupported++;
        }
        return new PlaylistFileContents(tracks, missing, unsupported);
    }

    /// <summary>Turns a playlist entry into a full local path; null for web addresses and nonsense.</summary>
    private static string? Resolve(string entry, string baseDir)
    {
        string s = entry.Trim().Trim('"');
        if (s.Length == 0) return null;

        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out Uri? uri) || !uri.IsFile) return null;
            s = uri.LocalPath;
        }
        else if (s.Contains("://", StringComparison.Ordinal))
        {
            return null;     // http:// streams and the like
        }

        try
        {
            s = s.Replace('/', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.IsPathRooted(s) ? s : Path.Combine(baseDir, s));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static IEnumerable<IReadOnlyList<string>> ReadM3u(string path)
    {
        // .m3u8 is UTF-8 by definition. Plain .m3u is traditionally the ANSI code page, but most players write UTF-8
        // today: read UTF-8 (or what a BOM says), and fall back to Latin-1 for an old file that is not valid UTF-8.
        byte[] bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes);
        }

        foreach (string line in text.Split('\n'))
        {
            string s = line.Trim();
            if (s.Length == 0 || s.StartsWith('#')) continue;
            yield return [s];
        }
    }

    private static IEnumerable<IReadOnlyList<string>> ReadNative(string path)
    {
        NativePlaylist doc;
        using (FileStream stream = File.OpenRead(path))
            doc = JsonSerializer.Deserialize(stream, Json.NativePlaylist)
                  ?? throw new InvalidDataException("The playlist file is empty.");

        foreach (NativeEntry e in doc.Tracks ?? [])
        {
            var candidates = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(e.Path)) candidates.Add(e.Path);
            if (!string.IsNullOrWhiteSpace(e.FullPath)) candidates.Add(e.FullPath);
            if (candidates.Count > 0) yield return candidates;
        }
    }

    // ------------------------------------------------------------------ writing

    /// <summary>
    /// Writes the tracks, in this order, as a playlist file; the extension picks the format (.afpl, or M3U for
    /// anything else). Written to a temporary file first, so a failure never leaves a half-written playlist behind.
    /// </summary>
    public static void Write(string playlistPath, IEnumerable<string> tracks, Func<string, TrackSummary?>? describe = null)
    {
        string full = Path.GetFullPath(playlistPath);
        string baseDir = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(baseDir);

        string temp = full + ".tmp";
        try
        {
            if (IsNative(full)) WriteNative(temp, baseDir, tracks, describe);
            else WriteM3u(temp, baseDir, tracks, describe);
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>The track's path relative to the playlist folder, or the full path when it is on another drive.</summary>
    private static string RelativeOrFull(string track, string baseDir)
    {
        string rel = Path.GetRelativePath(baseDir, track);
        return Path.IsPathRooted(rel) ? track : rel;
    }

    private static void WriteM3u(string path, string baseDir, IEnumerable<string> tracks, Func<string, TrackSummary?>? describe)
    {
        var sb = new StringBuilder();
        sb.Append("#EXTM3U\r\n");
        foreach (string track in tracks)
        {
            TrackSummary? info = describe?.Invoke(track);
            string title = DisplayName(track, info);
            sb.Append("#EXTINF:-1").Append(',').Append(title).Append("\r\n");
            sb.Append(RelativeOrFull(track, baseDir)).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteNative(string path, string baseDir, IEnumerable<string> tracks, Func<string, TrackSummary?>? describe)
    {
        var doc = new NativePlaylist
        {
            Format = "Audiofile Player playlist",
            Version = 1,
            Created = DateTimeOffset.Now,
            Tracks = tracks.Select(t =>
            {
                TrackSummary? info = describe?.Invoke(t);
                return new NativeEntry
                {
                    Path = RelativeOrFull(t, baseDir),
                    FullPath = t,
                    Title = NullIfBlank(info?.Title),
                    Artist = NullIfBlank(info?.Artist),
                    Album = NullIfBlank(info?.Album),
                };
            }).ToList(),
        };
        using FileStream stream = File.Create(path);
        JsonSerializer.Serialize(stream, doc, Json.NativePlaylist);
    }

    private static string DisplayName(string track, TrackSummary? info)
    {
        string? title = NullIfBlank(info?.Title), artist = NullIfBlank(info?.Artist);
        string name = title == null ? Path.GetFileNameWithoutExtension(track)
            : artist == null ? title
            : artist + " - " + title;
        return name.Replace('\r', ' ').Replace('\n', ' ');
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------------ .afpl document

    /// <summary>Writes letters such as æ, ø and é as they are, not as \u escapes, so the file is easy to read and edit.</summary>
    private static readonly NativeJson Json = new(new JsonSerializerOptions(NativeJson.Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    internal sealed class NativePlaylist
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public DateTimeOffset? Created { get; set; }
        public List<NativeEntry>? Tracks { get; set; }
    }

    internal sealed class NativeEntry
    {
        /// <summary>Relative to the playlist file's folder (or a full path when on another drive). Tried first.</summary>
        public string? Path { get; set; }

        /// <summary>The full path when the playlist was saved. Tried when <see cref="Path"/> does not exist.</summary>
        public string? FullPath { get; set; }

        // Informational only: lets a person (or another tool) read the list without opening every file.
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? Album { get; set; }
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PlaylistFile.NativePlaylist))]
internal sealed partial class NativeJson : JsonSerializerContext;
