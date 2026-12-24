using AudiofilePlayer.Core;
using NAudio;
using NAudio.Wave;

namespace AudiofilePlayer.Tests;

/// <summary>What the player does when there is no sound device, or it stops working.</summary>
public sealed class SoundDeviceTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly SilentEngine _engine = new();
    private readonly ManualContext _uiThread = new();
    private readonly MusicPlayer _player;
    private readonly List<string> _notices = [];

    public SoundDeviceTests()
    {
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_uiThread);
        try { _player = new MusicPlayer(_engine, new RecordingRemover()); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
        _player.Notice += (_, notice) => _notices.Add(notice);
    }

    public void Dispose()
    {
        _player.Dispose();
        _temp.Dispose();
    }

    private async Task PlayThreeTracks()
    {
        foreach (string f in new[] { "1.mp3", "2.mp3", "3.mp3" }) _temp.AddFile(f);
        await _player.LoadFolderAsync(_temp.Root, play: true);
    }

    private string? Current => Path.GetFileName(_player.CurrentPath);

    [Fact]
    public async Task Without_a_device_the_player_stays_on_the_track_instead_of_skipping_the_library()
    {
        _engine.HasDevice = false;

        await PlayThreeTracks();

        Assert.Equal("1.mp3", Current);
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.StartsWith("No sound device found", Assert.Single(_notices));
    }

    [Fact]
    public async Task Play_works_once_a_device_is_connected()
    {
        _engine.HasDevice = false;
        await PlayThreeTracks();

        _engine.HasDevice = true;
        _player.Play();

        Assert.Equal("1.mp3", Current);
        Assert.Equal(PlayerState.Playing, _player.State);
    }

    [Fact]
    public async Task A_device_that_fails_pauses_the_track_and_Play_continues_it()
    {
        await PlayThreeTracks();
        object? playing = _engine.Current;

        _engine.FailOutput(new MmException(MmResult.NoDriver, "waveOutWrite"));
        _uiThread.RunPosted();
        Assert.Equal(PlayerState.Paused, _player.State);
        Assert.StartsWith("The sound device stopped working", Assert.Single(_notices));

        _player.Play();
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Same(playing, _engine.Current);      // the same playing, not started over
        Assert.Equal("Sound is back", _notices.Last());
    }

    [Fact]
    public async Task Play_while_the_device_is_still_gone_stays_paused()
    {
        await PlayThreeTracks();
        _engine.HasDevice = false;
        _engine.FailOutput();
        _uiThread.RunPosted();

        _player.Play();

        Assert.Equal(PlayerState.Paused, _player.State);
        Assert.NotNull(_engine.Current);
        Assert.StartsWith("No sound device found", _notices.Last());
    }

    [Fact]
    public async Task A_failure_reported_after_the_output_was_opened_again_is_ignored()
    {
        await PlayThreeTracks();

        _engine.FailOutput();
        _player.Next();                 // opens it again before the report arrives
        _uiThread.RunPosted();

        Assert.Equal("2.mp3", Current);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task Another_error_than_the_device_is_shown_as_it_is()
    {
        await PlayThreeTracks();

        _engine.FailOutput(new IOException("The drive is gone."));
        _uiThread.RunPosted();

        Assert.Equal("Playback stopped: The drive is gone.", Assert.Single(_notices));
    }
}

/// <summary>The real engine with a stand-in for the sound card.</summary>
public sealed class AudioEngineOutputTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly List<FakeOutput> _outputs = [];
    private readonly AudioEngine _engine;
    private bool _hasDevice = true;

    public AudioEngineOutputTests() => _engine = new AudioEngine(() =>
    {
        var output = new FakeOutput { HasDevice = _hasDevice };
        _outputs.Add(output);
        return output;
    });

    public void Dispose()
    {
        _engine.Dispose();
        _temp.Dispose();
    }

    private string Track()
    {
        string path = _temp.PathOf("tone.wav");
        using var writer = new WaveFileWriter(path, new WaveFormat(44100, 16, 2));
        writer.Write(new byte[44100 * 4 * 5], 0, 44100 * 4 * 5);      // 5 seconds
        return path;
    }

    [Fact]
    public void Creating_the_engine_does_not_need_a_device()
    {
        using var engine = new AudioEngine(() => throw new MmException(MmResult.BadDeviceId, "waveOutOpen"));
        engine.SetVolume(0.5);
        engine.Pause();
        Assert.False(engine.IsOutputOpen);
    }

    [Fact]
    public void Playing_without_a_device_says_so_cleans_up_and_works_later()
    {
        string track = Track();
        _hasDevice = false;

        Assert.Throws<SoundDeviceException>(() => _engine.Play(track, 0, 0));
        Assert.Null(_engine.Current);
        Assert.True(_outputs[0].Disposed);

        _hasDevice = true;
        _engine.Play(track, 0, 0);
        Assert.True(_engine.IsOutputOpen);
        Assert.NotNull(_engine.Current);
    }

    [Fact]
    public void A_file_that_cannot_be_decoded_is_not_reported_as_a_missing_device()
    {
        Exception error = Assert.ThrowsAny<Exception>(() => _engine.Play(_temp.AddFile("empty.wav"), 0, 0));
        Assert.IsNotType<SoundDeviceException>(error);
    }

    [Fact]
    public void After_a_failure_Resume_opens_a_new_output_at_the_same_position()
    {
        var failures = new List<Exception?>();
        _engine.OutputFailed += failures.Add;
        _engine.Play(Track(), 0, 0);
        _engine.Seek(TimeSpan.FromSeconds(2));

        var error = new MmException(MmResult.NoDriver, "waveOutWrite");
        _outputs[0].Fail(error);
        Assert.Equal([error], failures);
        Assert.False(_engine.IsOutputOpen);

        _engine.Resume();
        Assert.True(_engine.IsOutputOpen);
        Assert.Equal(2, _outputs.Count);
        Assert.True(_outputs[0].Disposed);
        Assert.Equal(2, _engine.Position.TotalSeconds, 0.01);
        Assert.Single(failures);
    }

    [Fact]
    public void A_device_that_went_away_while_paused_is_opened_again()
    {
        _engine.Play(Track(), 0, 0);
        _engine.Pause();
        _outputs[0].Gone = true;

        _engine.Resume();

        Assert.True(_engine.IsOutputOpen);
        Assert.Equal(2, _outputs.Count);
    }

    [Fact]
    public void Pausing_and_closing_do_not_throw_when_the_device_is_gone()
    {
        _engine.Play(Track(), 0, 0);
        _outputs[0].Gone = true;
        _engine.Pause();
        _engine.Resume();
        _outputs[1].Gone = true;

        _engine.Dispose();

        Assert.All(_outputs, o => Assert.True(o.Disposed));
    }

    [Fact]
    public void Closing_the_engine_is_not_reported_as_a_failure()
    {
        bool failed = false;
        _engine.OutputFailed += _ => failed = true;
        _engine.Play(Track(), 0, 0);
        _engine.Dispose();
        Assert.False(failed);
    }

    /// <summary>Behaves like NAudio's WaveOutEvent, without a sound card.</summary>
    private sealed class FakeOutput : IWavePlayer
    {
        public bool HasDevice { get; init; }

        /// <summary>The device was unplugged: every call to it fails.</summary>
        public bool Gone { get; set; }

        public bool Disposed { get; private set; }
        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; } = 1;
        public WaveFormat OutputWaveFormat { get; private set; } = new();
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;

        public void Init(IWaveProvider waveProvider)
        {
            if (!HasDevice) throw new MmException(MmResult.BadDeviceId, "waveOutOpen");
            OutputWaveFormat = waveProvider.WaveFormat;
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
}
