namespace AudiofilePlayer.Core;

/// <summary>There is no working sound device to play through. The track is not to blame.</summary>
internal sealed class SoundDeviceException(Exception inner)
    : Exception("There is no working sound device.", inner);

/// <summary>What <see cref="MusicPlayer"/> needs from the sound output. <see cref="AudioEngine"/> is the real one; tests use a silent one.</summary>
internal interface IAudioEngine : IDisposable
{
    /// <summary>
    /// Raised on the audio thread when the current track is about to end (marshal to the UI thread!), with the
    /// <see cref="Current"/> it is about, so a signal that arrives after a skip can be recognised as outdated.
    /// </summary>
    event Action<object>? TrackEnding;

    /// <summary>
    /// The sound output stopped by itself, for example because the device was unplugged. Can be raised on any thread.
    /// The track stays loaded at its position; <see cref="Resume"/> opens the output again.
    /// </summary>
    event Action<Exception?>? OutputFailed;

    /// <summary>
    /// Raised on the audio thread when a <see cref="Pause"/> with a fade has become silent (marshal to the UI
    /// thread, and call <see cref="FinishPause"/> there).
    /// </summary>
    event Action? PauseFaded;

    /// <summary>False before the first track, and after the output failed until it has been opened again.</summary>
    bool IsOutputOpen { get; }

    /// <summary>Identifies this playing of a track (playing the same file again gives another object); null when nothing is loaded.</summary>
    object? Current { get; }

    TimeSpan Position { get; }
    TimeSpan Duration { get; }

    /// <summary>0..1 linear gain.</summary>
    void SetVolume(double volume);

    /// <summary>
    /// Starts a track. If something is already playing it fades out over <paramref name="transitionSeconds"/>
    /// while the new track fades in. <paramref name="leadSeconds"/> is how long before the end of the new track
    /// <see cref="TrackEnding"/> is raised (the crossfade length; 0 = at the very end).
    /// Throws <see cref="SoundDeviceException"/> if there is no working sound device, and something else if the
    /// file cannot be decoded.
    /// </summary>
    void Play(string path, double transitionSeconds, double leadSeconds);

    /// <summary>Pauses, after fading out over this many seconds. The track plays on until it is silent.</summary>
    void Pause(double fadeSeconds);

    /// <summary>Pauses the output after a fade, unless the track has been resumed or replaced since.</summary>
    void FinishPause();

    /// <summary>
    /// Continues after <see cref="Pause"/> or a failed output. If the pause faded out, the sound fades back in over
    /// this many seconds, from however quiet it had become. Throws <see cref="SoundDeviceException"/> if there is
    /// no working sound device.
    /// </summary>
    void Resume(double fadeSeconds);

    void Seek(TimeSpan to);

    /// <summary>Silences and closes every track, releasing the files.</summary>
    void Stop();
}
