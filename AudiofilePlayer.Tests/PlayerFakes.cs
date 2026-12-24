using System.Collections.Concurrent;
using AudiofilePlayer.Core;

namespace AudiofilePlayer.Tests;

/// <summary>Plays nothing, but keeps the current file open like the real engine, so deleting it only works after Stop.</summary>
internal sealed class SilentEngine : IAudioEngine
{
    private FileStream? _open;

    public event Action<object>? TrackEnding;
    public event Action<Exception?>? OutputFailed;
    public event Action? PauseFaded;

    /// <summary>False: there is no sound device to open.</summary>
    public bool HasDevice { get; set; } = true;

    public bool IsOutputOpen { get; private set; }

    /// <summary>File names that fail to play, like a file that can't be decoded.</summary>
    public HashSet<string> Unreadable { get; } = [];

    public object? Current => _open;
    public bool IsPaused { get; private set; }
    public TimeSpan Position => TimeSpan.Zero;
    public TimeSpan Duration => TimeSpan.FromMinutes(3);

    public void SetVolume(double volume) { }

    public void Play(string path, double transitionSeconds, double leadSeconds)
    {
        OpenOutput();
        if (Unreadable.Contains(Path.GetFileName(path))) throw new InvalidDataException("Can't decode " + path);
        var next = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _open?.Dispose();
        _open = next;
    }

    /// <summary>Paused, or fading out towards it.</summary>
    public double? PausedWithFade { get; private set; }

    public void Pause(double fadeSeconds)
    {
        PausedWithFade = fadeSeconds;
        if (fadeSeconds <= 0) IsPaused = true;
    }

    public void FinishPause() => IsPaused = true;

    /// <summary>The fade of a pause has become silent.</summary>
    public void EndPauseFade() => PauseFaded!();

    /// <summary>The fade-in asked for by the last Resume.</summary>
    public double ResumedWithFade { get; private set; }

    public void Resume(double fadeSeconds)
    {
        ResumedWithFade = fadeSeconds;
        OpenOutput();
        IsPaused = false;
    }

    private void OpenOutput()
    {
        if (!HasDevice) throw new SoundDeviceException(new InvalidOperationException("No device"));
        IsOutputOpen = true;
    }

    /// <summary>The sound device stops working while the output is open.</summary>
    public void FailOutput(Exception? error = null)
    {
        IsOutputOpen = false;
        OutputFailed!(error);
    }

    public void Seek(TimeSpan to) { }

    public void Stop()
    {
        _open?.Dispose();
        _open = null;
    }

    /// <summary>The current track reaches its end.</summary>
    public void EndTrack() => TrackEnding!(Current!);

    public void Dispose() => Stop();
}

/// <summary>Really deletes (test folders only) but never uses the Recycle Bin; notes what was asked for.</summary>
internal sealed class RecordingRemover : IFileRemover
{
    public List<(string Path, bool UseRecycleBin)> Deleted { get; } = [];

    /// <summary>When set, deleting fails with this and leaves everything in place.</summary>
    public Exception? Failure { get; set; }

    public void DeleteFile(string path, bool useRecycleBin)
    {
        if (Failure != null) throw Failure;
        File.Delete(path);
        Deleted.Add((path, useRecycleBin));
    }

    public void DeleteDirectory(string path, bool useRecycleBin)
    {
        if (Failure != null) throw Failure;
        Directory.Delete(path, recursive: true);
        Deleted.Add((path, useRecycleBin));
    }
}

/// <summary>Stands in for the UI thread: what the player posts to it runs when the test calls <see cref="RunPosted"/>.</summary>
internal sealed class ManualContext : SynchronizationContext
{
    private readonly ConcurrentQueue<Action> _posted = new();

    public override void Post(SendOrPostCallback callback, object? state) => _posted.Enqueue(() => callback(state));

    public void RunPosted()
    {
        while (_posted.TryDequeue(out Action? action)) action();
    }
}
