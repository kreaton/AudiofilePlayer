namespace AudiofilePlayer.Core;

/// <summary>What <see cref="MusicPlayer"/> needs from the sound output. <see cref="AudioEngine"/> is the real one; tests use a silent one.</summary>
internal interface IAudioEngine : IDisposable
{
    /// <summary>
    /// Raised on the audio thread when the current track is about to end (marshal to the UI thread!), with the
    /// <see cref="Current"/> it is about, so a signal that arrives after a skip can be recognised as outdated.
    /// </summary>
    event Action<object>? TrackEnding;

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
    /// Throws if the file cannot be decoded.
    /// </summary>
    void Play(string path, double transitionSeconds, double leadSeconds);

    void Pause();
    void Resume();
    void Seek(TimeSpan to);

    /// <summary>Silences and closes every track, releasing the files.</summary>
    void Stop();
}
