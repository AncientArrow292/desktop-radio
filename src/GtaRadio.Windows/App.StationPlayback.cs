using System.Net.Http;
using System.Runtime.Serialization;
using GtaRadio.Core;
using GtaRadio.Playback;
using SpotifyTrack = GtaRadio.Playback.SpotifyApiPlayback.SpotifyTrack;

namespace GtaRadio.Windows;

public partial class App
{
    private static readonly TimeSpan StationRetryInterval = TimeSpan.FromSeconds(15);
    private CancellationTokenSource? _stationPlayback;
    private CancellationTokenSource? _stationWarmup;
    private readonly Dictionary<string, SpotifyTrack[]> _preparedStations = new(StringComparer.Ordinal);
    private readonly RadioBroadcastClock _broadcast = new();
    private SpotifyTrack[]? _playingQueue;

    private async Task PauseForTuneAsync(bool allowTuningGap, CancellationToken cancellationToken)
    {
        await PauseRadioAsync();
        if (allowTuningGap) await Task.Delay(TuningDelay, cancellationToken);
    }

    private void LearnBroadcastDurations(SpotifyTrack[] tracks)
    {
        foreach (var track in tracks) _broadcast.LearnDuration(track.CatalogTrack, track.DurationMs);
    }

    private async Task WarmNearbyStationsAsync(RadioStation station, CancellationTokenSource warmup)
    {
        using (warmup)
        {
            try
            {
                var stations = _overlay?.Stations;
                if (stations is null || stations.Count < 2)
                {
                    return;
                }

                for (var index = 0; index < stations.Count; index++)
                {
                    if (stations[index].Id != station.Id)
                    {
                        continue;
                    }

                    foreach (var offset in new[] { 1, -1 })
                    {
                        var neighbor = stations[(index + offset + stations.Count) % stations.Count];
                        if (neighbor.TrackList.Count == 0) continue;
                        var (airing, _) = _broadcast.GetCurrent(neighbor, DateTimeOffset.UtcNow);
                        if (_preparedStations.TryGetValue(neighbor.Id, out var cached) && cached[0].CatalogTrack == airing) continue;

                        var tracks = await SpotifyApiPlayback.PrepareNextBatchAsync(neighbor, null, warmup.Token, airing);
                        warmup.Token.ThrowIfCancellationRequested();
                        LearnBroadcastDurations(tracks);
                        _preparedStations[neighbor.Id] = tracks;
                    }

                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or SerializationException or InvalidOperationException or OperationCanceledException)
            {
                // The selected station can still be prepared on demand.
            }
            finally
            {
                if (ReferenceEquals(_stationWarmup, warmup))
                {
                    _stationWarmup = null;
                }
            }
        }
    }

    private async Task FollowStationAsync(
        RadioStation station, string deviceId, SpotifyTrack[] tracks, int positionMs, CancellationTokenSource session)
    {
        using (session)
        {
            var cancellationToken = session.Token;
            var boundary = new SpotifyQueueBoundary();
            var now = DateTimeOffset.UtcNow;
            boundary.StartBatch(tracks, positionMs, now);
            var pollDelay = TimeSpan.FromMilliseconds(boundary.InitialPollMs(now));
            SpotifyTrack[]? nextBatch = null;
            var showRecovery = false;
            var serviceRetries = 0;
            var connectionRetries = 0;
            var networkLossRevision = _networkLossRevision;
            try
            {
                while (true)
                {
                    await Task.Delay(pollDelay, cancellationToken);
                    var playbackRequest = _playbackRequest;
                    try
                    {
                        var playback = await SpotifyApiPlayback.GetPlaybackAsync(cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (playback.DeviceId is not null && playback.DeviceId != deviceId)
                        {
                            _lastPlaybackDevice = null;
                            ClearPlayback();
                            _overlay?.RestorePlayback(null, null, false, "Playback moved to another Spotify device.");
                            _trayHost?.SetPlaybackStatus("Playback moved to another Spotify device.");
                            return;
                        }

                        now = DateTimeOffset.UtcNow;
                        var last = tracks[tracks.Length - 1];
                        var index = Array.FindIndex(tracks, track => track.Uri == playback.TrackUri);
                        var current = index >= 0 ? tracks[index] : null;
                        var connectionWasLost = connectionRetries > 0 || networkLossRevision != _networkLossRevision;
                        if (connectionWasLost && playbackRequest == _playbackRequest && _pendingStart is null && _retryTimer is null
                            && ShouldResumeAfterConnectionLoss(playback.DeviceId, current is not null, playback.IsPlaying))
                        {
                            ClearPlayback();
                            _lastPlaybackDevice = null;
                            _overlay?.ShowPlayback(station, null, ReconnectingStatus);
                            _trayHost?.SetPlaybackStatus(ReconnectingStatus);
                            ScheduleRetry(new RadioPlaybackRequestedEventArgs(station, true, false, false),
                                playbackRequest, 300, 0, networkRetries: 1);
                            return;
                        }

                        // If another track started while we were offline, leave that playback alone.
                        if (connectionWasLost && playback.IsPlaying && playback.TrackUri is not null && current is null
                            && playbackRequest == _playbackRequest && _pendingStart is null && _retryTimer is null)
                        {
                            ClearPlayback();
                            _overlay?.RestorePlayback(null, null, false, "Spotify started playing outside the radio.");
                            _trayHost?.SetPlaybackStatus("Spotify started playing outside the radio.");
                            return;
                        }
                        if (boundary.ReachedEnd(current, last, playback.ProgressMs, playback.IsPlaying, now))
                        {
                            nextBatch ??= await SpotifyApiPlayback.PrepareNextBatchAsync(station, last, cancellationToken);
                            await ContinueStationAsync(station, deviceId, nextBatch, cancellationToken);
                            tracks = nextBatch;
                            now = DateTimeOffset.UtcNow;
                            boundary.StartBatch(tracks, 0, now);
                            pollDelay = TimeSpan.FromMilliseconds(boundary.InitialPollMs(now));
                            nextBatch = null;
                            showRecovery = false;
                            serviceRetries = 0;
                            connectionRetries = 0;
                            networkLossRevision = _networkLossRevision;
                            continue;
                        }

                        if (current is not null && playback.IsPlaying && playback.ProgressMs is int observedPosition)
                        {
                            _broadcast.Observe(station, current.CatalogTrack, observedPosition, now);
                        }

                        pollDelay = TimeSpan.FromMilliseconds(boundary.Observe(current, tracks, playback.ProgressMs, playback.IsPlaying, now));
                        if (current is not null && playback.IsPlaying)
                        {
                            UpdateStationTrack(station, current);
                            if (showRecovery)
                            {
                                showRecovery = false;
                                _overlay?.ShowPlayback(station, current.Track);
                                _trayHost?.SetPlaybackStatus($"Radio on · {station.DisplayName}");
                            }
                            if (current == last && nextBatch is null)
                            {
                                nextBatch = await SpotifyApiPlayback.PrepareNextBatchAsync(station, last, cancellationToken);
                                LearnBroadcastDurations(nextBatch);
                            }
                        }
                        else if (playback.DeviceId is null && !showRecovery)
                        {
                            showRecovery = true;
                            const string noDevice = "Spotify has no active device. Open Spotify or use Spotify settings to choose one.";
                            _overlay?.ShowPlayback(station, null, noDevice);
                            _trayHost?.SetPlaybackStatus(noDevice);
                        }
                        serviceRetries = 0;
                        connectionRetries = 0;
                        networkLossRevision = _networkLossRevision;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                        && (ex is HttpRequestException or SerializationException or InvalidOperationException or OperationCanceledException))
                    {
                        if (ex is SpotifyQuotaExceededException)
                        {
                            _stationWarmup?.Cancel();
                            _trayHost?.SetPlaybackStatus(ex.Message);
                            _overlay?.ShowPlayback(station, null, ex.Message);
                            return;
                        }

                        if (ex is SpotifyRateLimitException limit)
                        {
                            showRecovery = true;
                            pollDelay = TimeSpan.FromMilliseconds(limit.RetryDelayMs);
                            _trayHost?.SetPlaybackStatus(limit.Message);
                            _overlay?.ShowPlayback(station, null, limit.Message);
                        }
                        else if (ex is SpotifyServiceUnavailableException service)
                        {
                            showRecovery = true;
                            pollDelay = TimeSpan.FromMilliseconds(service.RetryDelayMs(serviceRetries));
                            serviceRetries = Math.Min(3, serviceRetries + 1);
                            var message = $"{service.Message} Retrying at {DateTimeOffset.Now.Add(pollDelay):h:mm:ss tt}.";
                            _trayHost?.SetPlaybackStatus(message);
                            _overlay?.ShowPlayback(station, null, message);
                        }
                        else if (IsConnectionFailure(ex))
                        {
                            showRecovery = true;
                            pollDelay = TimeSpan.FromMilliseconds(Math.Min(15_000, NextConnectionRetryMs(connectionRetries)));
                            connectionRetries = Math.Min(connectionRetries + 1, 5);
                            _trayHost?.SetPlaybackStatus(ReconnectingStatus);
                            _overlay?.ShowPlayback(station, null, ReconnectingStatus);
                        }
                        else
                        {
                            pollDelay = StationRetryInterval;
                            if (ex is SpotifyDeviceUnavailableException)
                            {
                                showRecovery = true;
                                _trayHost?.SetPlaybackStatus(ex.Message);
                                _overlay?.ShowPlayback(station, null, ex.Message);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A power or station change ended this session.
            }
            finally
            {
                if (ReferenceEquals(_stationPlayback, session))
                {
                    _stationPlayback = null;
                }
            }
        }
    }

    private static bool ShouldResumeAfterConnectionLoss(string? activeDevice, bool isRadioTrack, bool isPlaying) =>
        !isPlaying && (activeDevice is null || isRadioTrack);

    private async Task ContinueStationAsync(
        RadioStation station, string deviceId, SpotifyTrack[] tracks, CancellationToken cancellationToken)
    {
        await _playbackLock.WaitAsync(cancellationToken);
        try
        {
            await SpotifyApiPlayback.PlayNextBatchAsync(deviceId, tracks, cancellationToken);
            _playingQueue = tracks;
            LearnBroadcastDurations(tracks);
            _broadcast.Observe(station, tracks[0].CatalogTrack, 0, DateTimeOffset.UtcNow);
            UpdateStationTrack(station, tracks[0]);
            _trayHost?.SetPlaybackStatus($"Radio on · {station.DisplayName}");
        }
        finally
        {
            _playbackLock.Release();
        }
    }

    private void UpdateStationTrack(RadioStation station, SpotifyTrack track)
    {
        if (_lastTrackUri == track.Uri)
        {
            return;
        }

        _lastTrackUri = track.Uri;
        _playingTrack = track.Track;
        RememberTrack(track);
        if (_pendingStart is null)
        {
            _overlay?.ShowPlayback(station, track.Track);
        }
    }

}
