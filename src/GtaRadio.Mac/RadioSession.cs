using System.Diagnostics;
using GtaRadio.Core;
using GtaRadio.Playback;
using SpotifyTrack = GtaRadio.Playback.SpotifyApiPlayback.SpotifyTrack;

namespace GtaRadio.Mac;

internal sealed class RadioSession(RadioSelectionState selection)
{
    private readonly SemaphoreSlim _playbackLock = new(1);
    private readonly Dictionary<string, (SpotifyTrack[] Tracks, int Position)> _bookmarks = new();
    private CancellationTokenSource? _pendingTune;
    private CancellationTokenSource? _pendingMonitor;
    private (string Id, bool IsLocalDesktop)? _lastDevice;
    private StationPlayback? _playing;

    public RadioSelectionState Selection { get; } = selection;
    public string Status { get; private set; } = "Radio off";
    public RadioTrack? Track { get; private set; }
    public int PollIntervalMs { get; private set; } = SpotifyQueueBoundary.DefaultPollMs;
    public event Action? Changed;

    public Task MoveAsync(int delta)
    {
        Selection.Move(delta);
        Changed?.Invoke();
        return Selection.IsRadioOn ? ApplyAsync() : Task.CompletedTask;
    }

    public Task ToggleAsync()
    {
        Selection.ToggleRadio();
        return ApplyAsync();
    }

    public Task TurnOffAsync()
    {
        Selection.Restore(Selection.SelectedIndex, false);
        return ApplyAsync();
    }

    public async Task RefreshTrackAsync()
    {
        if (_playing is not { } playing || !Selection.IsRadioOn || !await _playbackLock.WaitAsync(0))
        {
            return;
        }

        using var monitor = new CancellationTokenSource();
        _pendingMonitor = monitor;
        try
        {
            var sample = await SpotifyApiPlayback.GetPlaybackAsync(monitor.Token);
            monitor.Token.ThrowIfCancellationRequested();
            if (sample.DeviceId is not null && sample.DeviceId != playing.DeviceId)
            {
                _playing = null;
                _lastDevice = null;
                Track = null;
                Status = "Spotify switched devices";
                Selection.Restore(Selection.SelectedIndex, false);
                Changed?.Invoke();
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var last = playing.Tracks[^1];
            var track = playing.Tracks.FirstOrDefault(item => item.Uri == sample.TrackUri);
            if (playing.Boundary.ReachedEnd(track, last, sample.ProgressMs, sample.IsPlaying, now))
            {
                var next = playing.NextBatch
                    ?? await SpotifyApiPlayback.PrepareNextBatchAsync(playing.Station, last, monitor.Token);
                await SpotifyApiPlayback.PlayNextBatchAsync(playing.DeviceId, next, monitor.Token);
                playing.BeginBatch(next, positionMs: 0, DateTimeOffset.UtcNow);
                PollIntervalMs = playing.Boundary.InitialPollMs(DateTimeOffset.UtcNow);
                Track = next[0].Track;
                Status = "Radio on";
                Changed?.Invoke();
                return;
            }

            PollIntervalMs = playing.Boundary.Observe(track, playing.Tracks, sample.ProgressMs, sample.IsPlaying, now);
            if (track is not null && sample.IsPlaying)
            {
                if (Track != track.Track)
                {
                    Track = track.Track;
                    Changed?.Invoke();
                }

                if (track == last && playing.NextBatch is null)
                {
                    playing.NextBatch = await SpotifyApiPlayback.PrepareNextBatchAsync(playing.Station, last, monitor.Token);
                }
            }
        }
        catch (OperationCanceledException) when (monitor.IsCancellationRequested)
        {
            // Power or station selection changed while polling.
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or
            System.Runtime.Serialization.SerializationException or OperationCanceledException)
        {
            if (ex is SpotifyRateLimitException limit)
            {
                PollIntervalMs = limit.RetryDelayMs;
                Status = limit.Message;
                Changed?.Invoke();
            }
            else
            {
                PollIntervalMs = 15000;
            }
            Debug.WriteLine(ex.Message);
        }
        finally
        {
            _pendingMonitor = null;
            _playbackLock.Release();
        }
    }

    private async Task ApplyAsync()
    {
        _pendingTune?.Cancel();
        _pendingMonitor?.Cancel();
        using var tune = new CancellationTokenSource();
        _pendingTune = tune;
        var station = Selection.SelectedStation;
        var turnOn = Selection.IsRadioOn;
        Status = turnOn ? "Tuning…" : "Turning off…";
        Track = null;
        Changed?.Invoke();

        await _playbackLock.WaitAsync();
        try
        {
            tune.Token.ThrowIfCancellationRequested();
            if (_playing is { } current)
            {
                await PauseAsync(current, turnOn);
                if (turnOn)
                {
                    await Task.Delay(150, tune.Token);
                }
            }

            if (!turnOn)
            {
                _bookmarks.Clear();
                _lastDevice = null;
                Status = "Radio off";
                return;
            }

            if (station.TrackList.Count == 0)
            {
                Status = "No playable tracks in this station";
                return;
            }

            tune.Token.ThrowIfCancellationRequested();
            var canResume = _bookmarks.TryGetValue(station.Id, out var bookmark);
            var playback = await SpotifyApiPlayback.PlayStationAsync(
                station, null, canResume ? bookmark.Tracks : null, canResume ? bookmark.Position : null,
                _lastDevice, Task.CompletedTask, tune.Token);

            _playing = new StationPlayback(station, playback.DeviceId, playback.Tracks);
            var now = DateTimeOffset.UtcNow;
            _playing.Boundary.StartBatch(playback.Tracks, playback.PositionMs, now);
            PollIntervalMs = _playing.Boundary.InitialPollMs(now);
            _lastDevice = (playback.DeviceId, playback.IsLocalDesktop);
            _bookmarks.Remove(station.Id);
            if (!tune.IsCancellationRequested)
            {
                Track = playback.Tracks[0].Track;
                Status = "Radio on";
            }
        }
        catch (OperationCanceledException) when (tune.IsCancellationRequested)
        {
            // The current command owns the next change.
        }
        catch (Exception ex)
        {
            if (!tune.IsCancellationRequested)
            {
                Selection.Restore(Selection.SelectedIndex, _playing is not null);
                Status = ex is InvalidOperationException ? ex.Message : "Spotify is unavailable. Try again.";
            }
        }
        finally
        {
            if (ReferenceEquals(_pendingTune, tune))
            {
                _pendingTune = null;
                Changed?.Invoke();
            }
            _playbackLock.Release();
        }
    }

    private async Task PauseAsync(StationPlayback playback, bool remember)
    {
        if (remember)
        {
            try
            {
                var sample = await SpotifyApiPlayback.GetPlaybackAsync(CancellationToken.None);
                var index = Array.FindIndex(playback.Tracks, track => track.Uri == sample.TrackUri);
                if (sample.DeviceId == playback.DeviceId && sample.ProgressMs is int progress && index >= 0)
                {
                    _bookmarks[playback.Station.Id] = (playback.Tracks[index..], progress);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or
                System.Runtime.Serialization.SerializationException or OperationCanceledException)
            {
                Debug.WriteLine(ex.Message);
            }
        }

        await SpotifyApiPlayback.PauseAsync(playback.DeviceId);
        _playing = null;
        PollIntervalMs = SpotifyQueueBoundary.DefaultPollMs;
    }

    private sealed class StationPlayback(RadioStation station, string deviceId, SpotifyTrack[] tracks)
    {
        public RadioStation Station { get; } = station;
        public string DeviceId { get; } = deviceId;
        public SpotifyTrack[] Tracks { get; private set; } = tracks;
        public SpotifyTrack[]? NextBatch { get; set; }
        public SpotifyQueueBoundary Boundary { get; } = new();

        public void BeginBatch(SpotifyTrack[] next, int positionMs, DateTimeOffset now)
        {
            Tracks = next;
            NextBatch = null;
            Boundary.StartBatch(next, positionMs, now);
        }
    }
}
