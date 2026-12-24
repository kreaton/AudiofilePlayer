using AudiofilePlayer.Core;
using NAudio.Wave;

namespace AudiofilePlayer.Tests;

/// <summary>Fading out on pause and back in on resume, listening to what the real engine sends to the sound card.</summary>
public sealed class PauseFadeTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeOutput _output = new() { HasDevice = true };
    private readonly AudioEngine _engine;
    private int _faded;

    public PauseFadeTests()
    {
        _engine = new AudioEngine(() => _output);
        _engine.SetVolume(1);
        _engine.PauseFaded += () => _faded++;
    }

    public void Dispose()
    {
        _engine.Dispose();
        _temp.Dispose();
    }

    /// <summary>A track that is equally loud (0.5) from start to end.</summary>
    private string Track(string name = "loud.wav", int seconds = 20)
    {
        string path = _temp.PathOf(name);
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2));
        writer.WriteSamples(Enumerable.Repeat(0.5f, 44100 * 2 * seconds).ToArray(), 0, 44100 * 2 * seconds);
        return path;
    }

    private void AssertFalls(float[] peaks) => Assert.All(peaks.Zip(peaks.Skip(1)), p => Assert.True(p.Second <= p.First));
    private void AssertRises(float[] peaks) => Assert.All(peaks.Zip(peaks.Skip(1)), p => Assert.True(p.Second >= p.First));

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Pausing_fades_out_over_the_chosen_time_and_then_pauses_the_output(int seconds)
    {
        _engine.Play(Track(), 0, 0);
        _engine.Pause(seconds);

        float[] sound = _output.Listen(seconds);

        AssertFalls(sound);
        Assert.Equal(0.5, sound[0], 0.01);
        Assert.Equal(0.25, sound[sound.Length / 2], 0.01);
        Assert.Equal(0, sound[^1], 0.01);
        _output.Listen(0.05);
        Assert.Equal(1, _faded);
        Assert.Equal(PlaybackState.Playing, _output.PlaybackState);

        _engine.FinishPause();
        Assert.Equal(PlaybackState.Paused, _output.PlaybackState);
    }

    [Fact]
    public void Resuming_fades_back_in_from_where_it_became_silent()
    {
        _engine.Play(Track(), 0, 0);
        _engine.Pause(2);
        _output.Listen(3);
        Assert.Equal(2, _engine.Position.TotalSeconds, 0.05);      // it stood still in the silence
        _engine.FinishPause();

        _engine.Resume(2);
        float[] sound = _output.Listen(3);

        AssertRises(sound);
        Assert.Equal(0, sound[0], 0.01);
        Assert.Equal(0.25, sound[100], 0.01);
        Assert.Equal(0.5, sound[205], 0.001);
        Assert.Equal(5, _engine.Position.TotalSeconds, 0.05);
    }

    [Fact]
    public void Resuming_halfway_the_fade_turns_it_around_without_a_jump()
    {
        _engine.Play(Track(), 0, 0);
        _engine.Pause(2);
        _output.Listen(1);

        _engine.Resume(2);
        float[] sound = _output.Listen(2);

        AssertRises(sound);
        Assert.Equal(0.25, sound[0], 0.01);
        Assert.Equal(0.5, sound[^1], 0.001);
        Assert.Equal(0, _faded);
    }

    [Fact]
    public void Pausing_halfway_the_fade_in_turns_it_around_without_a_jump()
    {
        _engine.Play(Track(), 0, 0);
        _engine.Pause(1);
        _output.Listen(1.1);
        _engine.Resume(2);
        _output.Listen(1);

        _engine.Pause(2);
        float[] sound = _output.Listen(1.1);

        AssertFalls(sound);
        Assert.Equal(0.25, sound[0], 0.01);
        Assert.Equal(0, sound[^1]);
        Assert.Equal(2, _faded);
    }

    [Fact]
    public void Zero_seconds_pauses_and_resumes_at_once()
    {
        _engine.Play(Track(), 0, 0);
        _output.Listen(0.1);

        _engine.Pause(0);
        Assert.Equal(PlaybackState.Paused, _output.PlaybackState);

        _engine.Resume(0);
        Assert.All(_output.Listen(0.1), p => Assert.Equal(0.5f, p));
    }

    [Fact]
    public void A_late_end_of_the_fade_does_not_pause_a_track_that_was_resumed()
    {
        _engine.Play(Track(), 0, 0);
        _engine.Pause(1);
        _output.Listen(1.1);
        _engine.Resume(1);

        _engine.FinishPause();

        Assert.Equal(PlaybackState.Playing, _output.PlaybackState);
    }

    [Fact]
    public void Another_track_after_a_faded_pause_starts_at_full_volume_and_the_old_one_stays_silent()
    {
        _engine.Play(Track("a.wav"), 0, 0);
        _engine.Pause(1);
        _output.Listen(1.1);
        _engine.FinishPause();

        _engine.Play(Track("b.wav"), 0, 0);
        _engine.Resume(0);

        Assert.All(_output.Listen(1), p => Assert.Equal(0.5f, p));
    }

    [Fact]
    public void Another_track_halfway_the_fade_never_makes_the_old_one_louder()
    {
        _engine.Play(Track("a.wav"), 0, 0);
        _engine.Pause(2);
        _output.Listen(1.5);                         // down to a quarter: 0.125

        _engine.Play(Track("b.wav"), 2, 0);          // crossfade
        _engine.Resume(0);
        float[] sound = _output.Listen(2.1);

        AssertRises(sound);
        Assert.Equal(0.125, sound[0], 0.01);
        Assert.Equal(0.5, sound[^1], 0.001);
    }

    [Fact]
    public void Stopping_during_a_fade_leaves_the_next_track_at_full_volume()
    {
        _engine.Play(Track("a.wav"), 0, 0);
        _engine.Pause(2);
        _output.Listen(1);
        _engine.Stop();

        _engine.Play(Track("b.wav"), 0, 0);

        Assert.All(_output.Listen(0.5), p => Assert.Equal(0.5f, p));
    }
}

/// <summary>What the player does with the fade: its state, and what happens at the end of a track.</summary>
public sealed class PlayerPauseFadeTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly SilentEngine _engine = new();
    private readonly ManualContext _uiThread = new();
    private readonly MusicPlayer _player;

    public PlayerPauseFadeTests()
    {
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_uiThread);
        try { _player = new MusicPlayer(_engine, new RecordingRemover()) { PauseFadeSeconds = 3 }; }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    public void Dispose()
    {
        _player.Dispose();
        _temp.Dispose();
    }

    private async Task PlayTwoTracks()
    {
        _temp.AddFile("1.mp3");
        _temp.AddFile("2.mp3");
        await _player.LoadFolderAsync(_temp.Root, play: true);
    }

    [Fact]
    public async Task The_player_is_paused_at_once_and_the_output_when_it_is_silent()
    {
        await PlayTwoTracks();

        _player.Pause();
        Assert.Equal((PlayerState.Paused, 3, false), (_player.State, _engine.PausedWithFade, _engine.IsPaused));

        _engine.EndPauseFade();
        _uiThread.RunPosted();
        Assert.True(_engine.IsPaused);

        _player.Play();
        Assert.Equal((PlayerState.Playing, 3), (_player.State, _engine.ResumedWithFade));
    }

    [Fact]
    public async Task Playing_again_before_the_end_of_the_fade_is_handled_keeps_playing()
    {
        await PlayTwoTracks();
        _player.Pause();
        _engine.EndPauseFade();
        _player.Play();

        _uiThread.RunPosted();

        Assert.False(_engine.IsPaused);
    }

    [Fact]
    public async Task A_track_that_ends_during_the_fade_continues_with_the_next_one()
    {
        await PlayTwoTracks();
        _player.Pause();
        _engine.EndTrack();
        _uiThread.RunPosted();
        Assert.Equal((PlayerState.Paused, "1.mp3"), (_player.State, Path.GetFileName(_player.CurrentPath)));

        _player.Play();

        Assert.Equal((PlayerState.Playing, "2.mp3"), (_player.State, Path.GetFileName(_player.CurrentPath)));
    }

    [Fact]
    public async Task A_new_track_does_not_fade_in()
    {
        await PlayTwoTracks();
        _player.Pause();

        _player.Next();

        Assert.Equal((PlayerState.Playing, 0), (_player.State, _engine.ResumedWithFade));
    }
}
