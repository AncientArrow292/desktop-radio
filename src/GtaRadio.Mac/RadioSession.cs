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
    private (string Id, bool IsLocalDesktop)? _lastDevice;
    private (string StationId, string DeviceId, SpotifyTrack[] Tracks)? _playing;

    public RadioSelectionState Selection { get; } = selection;
    public string Status { get; private set; } = "Radio off";
    public RadioTrack? Track { get; private set; }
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
        if (_playing is not { } playing || !await _playbackLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            var sample = await SpotifyApiPlayback.GetPlaybackAsync(CancellationToken.None);
            var track = playing.Tracks.FirstOrDefault(item => item.Uri == sample.TrackUri);
            if (sample.DeviceId == playing.DeviceId && sample.IsPlaying && track is not null && Track != track.Track)
            {
                Track = track.Track;
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or
            System.Runtime.Serialization.SerializationException or OperationCanceledException)
        {
            Debug.WriteLine(ex.Message);
        }
        finally
        {
            _playbackLock.Release();
        }
    }

    private async Task ApplyAsync()
    {
        _pendingTune?.Cancel();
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

            _playing = (station.Id, playback.DeviceId, playback.Tracks);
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

    private async Task PauseAsync((string StationId, string DeviceId, SpotifyTrack[] Tracks) playback, bool remember)
    {
        if (remember)
        {
            try
            {
                var sample = await SpotifyApiPlayback.GetPlaybackAsync(CancellationToken.None);
                var index = Array.FindIndex(playback.Tracks, track => track.Uri == sample.TrackUri);
                if (sample.DeviceId == playback.DeviceId && sample.ProgressMs is int progress && index >= 0)
                {
                    _bookmarks[playback.StationId] = (playback.Tracks[index..], progress);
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
    }
}
