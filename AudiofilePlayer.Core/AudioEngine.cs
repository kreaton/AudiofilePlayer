using NAudio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudiofilePlayer.Core;

/// <summary>
/// One playing track: decodes the file, converts it to 44.1 kHz stereo float, and applies a
/// fade-in / fade-out gain envelope. Several voices are summed by the mixer, which is what
/// makes crossfading possible.
/// </summary>
internal sealed class Voice : ISampleProvider, IDisposable
{
    private readonly object _lock = new();
    private readonly AudioFileReader _reader;
    private readonly ISampleProvider _source;
    private readonly int _rate;

    private float _gain = 1f, _target = 1f, _step;
    private bool _endWhenSilent, _suppressEnding, _endingRaised, _disposed;
    private double _leadSeconds;

    /// <summary>Raised on the audio thread when this voice is within the lead time of its end (or has hit the end).</summary>
    public event Action<Voice>? Ending;

    public Voice(string path, int sampleRate)
    {
        _rate = sampleRate;
        FilePath = path;
        _reader = new AudioFileReader(path);
        Duration = _reader.TotalTime;
        try
        {
            ISampleProvider src = _reader;
            if (src.WaveFormat.Channels > 2)
                src = new StereoDownmixSampleProvider(src);      // before resampling: fewer channels to resample
            if (src.WaveFormat.SampleRate != sampleRate)
                src = new WdlResamplingSampleProvider(src, sampleRate);
            if (src.WaveFormat.Channels == 1)
                src = new MonoToStereoSampleProvider(src);       // after resampling: half the work
            _source = src;
        }
        catch
        {
            _reader.Dispose();
            throw;
        }
    }

    public string FilePath { get; }
    public TimeSpan Duration { get; }
    public WaveFormat WaveFormat => _source.WaveFormat;

    public TimeSpan Position
    {
        get { lock (_lock) { return _disposed ? TimeSpan.Zero : _reader.CurrentTime; } }
    }

    public TimeSpan Remaining
    {
        get
        {
            var r = Duration - Position;
            return r < TimeSpan.Zero ? TimeSpan.Zero : r;
        }
    }

    public void Seek(TimeSpan to)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (to < TimeSpan.Zero) to = TimeSpan.Zero;
            if (to > Duration) to = Duration;
            _reader.CurrentTime = to;
        }
    }

    public void SetLead(double seconds)
    {
        lock (_lock) { _leadSeconds = seconds; }
    }

    public void FadeIn(double seconds)
    {
        lock (_lock)
        {
            if (seconds <= 0) { _gain = _target = 1f; _step = 0; return; }
            _gain = 0f;
            _target = 1f;
            _step = 1f / (float)Math.Max(1.0, seconds * _rate);
        }
    }

    /// <summary>Lowers the volume this voice is at now, for one that is about to fade out.</summary>
    public void ScaleGain(float factor)
    {
        lock (_lock) { _gain *= factor; }
    }

    /// <summary>Fades to silence, after which the voice ends itself and is removed from the mixer.</summary>
    public void FadeOutAndEnd(double seconds)
    {
        lock (_lock)
        {
            _suppressEnding = true;     // an outgoing voice must not trigger "next track" again
            _endWhenSilent = true;
            _target = 0f;
            if (seconds <= 0) { _gain = 0f; _step = 0; return; }
            _step = -_gain / (float)Math.Max(1.0, seconds * _rate);
        }
    }

    public int Read(Span<float> buffer)
    {
        lock (_lock)
        {
            if (_disposed) return 0;
            if (_endWhenSilent && _gain <= 0f) return 0;

            int read = _source.Read(buffer);

            if (_gain != 1f || _target != 1f)
            {
                for (int i = 0; i < read; i += 2)   // one stereo frame at a time
                {
                    if (_gain != _target)
                    {
                        _gain += _step;
                        if (_step == 0 || (_step > 0 && _gain >= _target) || (_step < 0 && _gain <= _target))
                            _gain = _target;
                    }
                    buffer[i] *= _gain;
                    if (i + 1 < read) buffer[i + 1] *= _gain;
                }
            }

            if (!_endingRaised && !_suppressEnding)
            {
                bool atEnd = read < buffer.Length;
                if (atEnd || (Duration - _reader.CurrentTime).TotalSeconds <= _leadSeconds)
                {
                    _endingRaised = true;
                    Ending?.Invoke(this);
                }
            }
            return read;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _reader.Dispose();
        }
    }
}

/// <summary>
/// Fades everything that is playing out before a pause and back in after it. Once silent it reads nothing more, so
/// the tracks stay where they are.
/// </summary>
internal sealed class PauseFade(ISampleProvider source) : ISampleProvider
{
    private readonly object _lock = new();
    private float _gain = 1f, _step;      // _step < 0: fading out or silent
    private bool _silent;

    /// <summary>Raised on the audio thread when a fade-out has reached silence.</summary>
    public event Action? Silent;

    public WaveFormat WaveFormat => source.WaveFormat;

    public bool IsSilent
    {
        get { lock (_lock) { return _silent; } }
    }

    public void FadeOut(double seconds)
    {
        lock (_lock) { _step = -Step(seconds); }
    }

    /// <summary>Undoes a fade-out, from however far it got. Does nothing if there was none.</summary>
    public void FadeIn(double seconds)
    {
        lock (_lock)
        {
            if (_step >= 0) return;
            _step = Step(seconds);
            _silent = false;
        }
    }

    /// <summary>
    /// Back to full volume at once, for a new track. During or after a fade-out, <paramref name="handOver"/> gets the
    /// volume it had reached, so what was playing can continue from there.
    /// </summary>
    public void Reset(Action<float> handOver)
    {
        lock (_lock)
        {
            if (_step >= 0) return;
            handOver(_gain);
            _gain = 1f;
            _step = 0;
            _silent = false;
        }
    }

    private float Step(double seconds) => 1f / (float)Math.Max(1.0, seconds * WaveFormat.SampleRate);

    public int Read(Span<float> buffer)
    {
        int read;
        lock (_lock)
        {
            if (_silent)
            {
                buffer.Clear();
                return buffer.Length;
            }

            read = source.Read(buffer);
            if (_step == 0) return read;

            for (int i = 0; i < read; i += 2)   // one stereo frame at a time
            {
                _gain = Math.Clamp(_gain + _step, 0f, 1f);
                buffer[i] *= _gain;
                if (i + 1 < read) buffer[i + 1] *= _gain;
            }
            if (_gain >= 1f && _step > 0) _step = 0;
            _silent = _gain <= 0f;
            if (!_silent) return read;
        }
        Silent?.Invoke();
        return read;
    }
}

/// <summary>
/// Folds a multichannel track (quad, 5.1, 7.1) down to stereo: front left/right as they are, the centre at -3 dB
/// into both sides, surrounds at -3 dB into their own side, and the LFE (subwoofer) channel left out.
/// The decoders don't pass on which speaker each channel is for, so the standard Windows channel order for the
/// channel count is assumed. The result is scaled so a loud passage on every channel at once cannot clip.
/// </summary>
internal sealed class StereoDownmixSampleProvider : ISampleProvider
{
    private const float Minus3dB = 0.7071f;

    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly float[] _left, _right;     // how much of each input channel goes into each output side
    private float[] _buffer = [];

    public StereoDownmixSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        _left = new float[_channels];
        _right = new float[_channels];

        _left[0] = 1f;
        _right[1] = 1f;
        int c = 2;
        if (_channels is 3 or >= 5) { _left[c] = _right[c] = Minus3dB; c++; }   // centre (quad has none)
        if (_channels >= 6) c++;                                                // LFE
        for (bool left = true; c < _channels; c++, left = !left)               // surround pairs
            (left ? _left : _right)[c] = Minus3dB;

        float scale = 1f / Math.Max(_left.Sum(), _right.Sum());
        for (int i = 0; i < _channels; i++)
        {
            _left[i] *= scale;
            _right[i] *= scale;
        }
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<float> buffer)
    {
        int frames = buffer.Length / 2;
        int needed = frames * _channels;
        if (_buffer.Length < needed) _buffer = new float[needed];

        int framesRead = _source.Read(_buffer.AsSpan(0, needed)) / _channels;
        for (int f = 0; f < framesRead; f++)
        {
            float l = 0f, r = 0f;
            int first = f * _channels;
            for (int ch = 0; ch < _channels; ch++)
            {
                float s = _buffer[first + ch];
                l += s * _left[ch];
                r += s * _right[ch];
            }
            buffer[2 * f] = l;
            buffer[2 * f + 1] = r;
        }
        return framesRead * 2;
    }
}

/// <summary>
/// Plays voices through the sound card: voices -> mixer -> pause fade -> master volume -> WaveOut.
/// The output is opened for the first track and then runs continuously (silence when nothing plays), so
/// pause/resume is trivial. If the sound device goes away, it is opened again by the next Play or Resume.
/// Call it on one thread; only the events come from others.
/// </summary>
internal sealed class AudioEngine : IAudioEngine
{
    public const int SampleRate = 44100;

    private readonly Func<IWavePlayer> _createOutput;
    private IWavePlayer? _out;
    private readonly MixingSampleProvider _mixer;
    private readonly PauseFade _pauseFade;
    private readonly VolumeSampleProvider _master;
    private readonly object _lock = new();
    private readonly List<Voice> _voices = new();
    private Voice? _current;

    public event Action<object>? TrackEnding;
    public event Action<Exception?>? OutputFailed;

    public event Action? PauseFaded
    {
        add => _pauseFade.Silent += value;
        remove => _pauseFade.Silent -= value;
    }

    public AudioEngine() : this(() => new WaveOut { BufferMilliseconds = 60 })
    {
    }

    /// <summary>For tests, which stand in for a sound device that is missing or fails.</summary>
    internal AudioEngine(Func<IWavePlayer> createOutput)
    {
        _createOutput = createOutput;
        _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2)) { ReadFully = true };
        _mixer.MixerInputEnded += OnMixerInputEnded;
        _pauseFade = new PauseFade(_mixer);
        _master = new VolumeSampleProvider(_pauseFade);
    }

    public bool IsOutputOpen => _out is { } o && o.PlaybackState != PlaybackState.Stopped;

    public Voice? Current => Volatile.Read(ref _current);
    object? IAudioEngine.Current => Current;
    public TimeSpan Position => Current?.Position ?? TimeSpan.Zero;
    public TimeSpan Duration => Current?.Duration ?? TimeSpan.Zero;

    public void SetVolume(double volume) => _master.Volume = (float)Math.Clamp(volume, 0.0, 1.0);

    public void Play(string path, double transitionSeconds, double leadSeconds)
    {
        OpenOutput();      // first, so a missing device is not mistaken for an unreadable file
        var v = new Voice(path, SampleRate);

        double half = v.Duration.TotalSeconds / 2;     // short tracks get a shorter crossfade
        transitionSeconds = Math.Clamp(transitionSeconds, 0, half);
        leadSeconds = Math.Clamp(leadSeconds, 0, half);

        v.SetLead(leadSeconds);
        v.Ending += OnVoiceEnding;
        ResetPauseFade();

        var old = Volatile.Read(ref _current);
        Volatile.Write(ref _current, v);
        lock (_lock) { _voices.Add(v); }

        if (old != null)
        {
            old.FadeOutAndEnd(Math.Min(transitionSeconds, old.Remaining.TotalSeconds));
            if (transitionSeconds > 0) v.FadeIn(transitionSeconds);
        }

        _mixer.AddMixerInput(v);
    }

    public void Pause(double fadeSeconds)
    {
        if (fadeSeconds > 0 && IsOutputOpen) _pauseFade.FadeOut(fadeSeconds);
        else PauseOutput();
    }

    public void FinishPause()
    {
        if (_pauseFade.IsSilent && IsOutputOpen) PauseOutput();
    }

    private void PauseOutput()
    {
        try { _out?.Pause(); }
        catch (MmException) { CloseOutput(); }      // the device is gone; Resume opens it again
    }

    /// <summary>Ends a pause fade for good; what is still playing keeps the volume it had faded to.</summary>
    private void ResetPauseFade() => _pauseFade.Reset(reached =>
    {
        lock (_lock)
        {
            foreach (var v in _voices) v.ScaleGain(reached);
        }
    });

    public void Resume(double fadeSeconds)
    {
        _pauseFade.FadeIn(fadeSeconds);
        if (_out?.PlaybackState == PlaybackState.Paused)
        {
            try { _out.Play(); }
            catch (MmException) { CloseOutput(); }
        }
        OpenOutput();
    }

    /// <summary>Opens the sound device unless it is open already.</summary>
    private void OpenOutput()
    {
        if (IsOutputOpen) return;
        CloseOutput();
        try
        {
            _out = _createOutput();
            _out.PlaybackStopped += OnPlaybackStopped;
            _out.Init(_master);
            _out.Play();
        }
        catch (Exception ex)
        {
            CloseOutput();
            throw new SoundDeviceException(ex);
        }
    }

    private void CloseOutput()
    {
        if (_out is not { } output) return;
        _out = null;                                // first: this stop is not a failure to report
        output.PlaybackStopped -= OnPlaybackStopped;
        try { output.Stop(); } catch (MmException) { /* the device is gone; Dispose still has to clean up */ }
        output.Dispose();
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (ReferenceEquals(sender, _out)) OutputFailed?.Invoke(e.Exception);
    }

    public void Seek(TimeSpan to) => Current?.Seek(to);

    public void Stop()
    {
        Volatile.Write(ref _current, null);
        List<Voice> toDispose;
        lock (_lock)
        {
            toDispose = new List<Voice>(_voices);
            _voices.Clear();
        }
        _mixer.RemoveAllMixerInputs();
        foreach (var v in toDispose) v.Dispose();
        ResetPauseFade();
    }

    private void OnVoiceEnding(Voice v)
    {
        if (ReferenceEquals(v, Volatile.Read(ref _current)))
            TrackEnding?.Invoke(v);
    }

    private void OnMixerInputEnded(object? sender, SampleProviderEventArgs e)
    {
        if (e.SampleProvider is Voice v)
        {
            lock (_lock) { _voices.Remove(v); }
            v.Dispose();
        }
    }

    public void Dispose()
    {
        Stop();
        CloseOutput();
    }
}
