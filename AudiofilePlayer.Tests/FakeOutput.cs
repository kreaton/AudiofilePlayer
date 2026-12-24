using NAudio;
using NAudio.Wave;

namespace AudiofilePlayer.Tests;

/// <summary>Behaves like NAudio's WaveOut, without a sound card.</summary>
internal sealed class FakeOutput : IWavePlayer
{
    public bool HasDevice { get; init; }

    /// <summary>The device was unplugged: every call to it fails.</summary>
    public bool Gone { get; set; }

    public bool Disposed { get; private set; }
    public PlaybackState PlaybackState { get; private set; }
    public float Volume { get; set; } = 1;
    public WaveFormat OutputWaveFormat { get; private set; } = new();
    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    private IWaveProvider? _source;

    public void Init(IWaveProvider waveProvider)
    {
        if (!HasDevice) throw new MmException(MmResult.BadDeviceId, "waveOutOpen");
        _source = waveProvider;
        OutputWaveFormat = waveProvider.WaveFormat;
    }

    /// <summary>Plays this much, if it is not paused, and returns the loudest sample of every 10 ms.</summary>
    public float[] Listen(double seconds)
    {
        var peaks = new List<float>();
        var block = new byte[441 * 2 * sizeof(float)];
        for (int n = (int)Math.Round(seconds * 100); n > 0 && PlaybackState == PlaybackState.Playing; n--)
        {
            _source!.Read(block);
            peaks.Add(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(block).ToArray().Max(Math.Abs));
        }
        return peaks.ToArray();
    }

    public void Play()
    {
        ThrowIfGone();
        PlaybackState = PlaybackState.Playing;
    }

    public void Pause()
    {
        ThrowIfGone();
        PlaybackState = PlaybackState.Paused;
    }

    public void Stop()
    {
        if (PlaybackState == PlaybackState.Stopped) return;
        PlaybackState = PlaybackState.Stopped;
        ThrowIfGone();
        PlaybackStopped?.Invoke(this, new StoppedEventArgs());
    }

    public void Fail(Exception error)
    {
        PlaybackState = PlaybackState.Stopped;
        PlaybackStopped?.Invoke(this, new StoppedEventArgs(error));
    }

    public void Dispose()
    {
        Stop();
        Disposed = true;
    }

    private void ThrowIfGone()
    {
        if (Gone) throw new MmException(MmResult.InvalidHandle, "waveOut");
    }
}
