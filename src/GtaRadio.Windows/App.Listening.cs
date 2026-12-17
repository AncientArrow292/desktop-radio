using System.IO;
using System.Windows.Threading;
using GtaRadio.Core;
using GtaRadio.Playback;

namespace GtaRadio.Windows;

public partial class App
{
    private IReadOnlyList<RadioStation> _standardStations = Array.Empty<RadioStation>();
    private LocalSpokenPlayback? _localAudio;
    private SpokenAudioWindow? _spokenAudioWindow;
    private ControllerRadioControls? _controller;
    private DispatcherTimer? _captionTimer;

    private void InitializeListening(RadioLibrary library, RadioOverlayWindow overlay, TrayHost tray)
    {
        _standardStations = overlay.Stations.ToArray();
        _localAudio = new LocalSpokenPlayback();
        _localAudio.StatusChanged += OnLocalAudioStatusChanged;
        _controller = new ControllerRadioControls(overlay.TurnRadioOff, () =>
        {
            if (library.ListeningMode == RadioListeningMode.Vehicle)
                ChangeListeningMode(RadioListeningMode.Parked);
        });
        _controller.SetEnabled(library.ControllerEnabled);
        _localAudio.SetVolume(library.LocalVolume, library.ListeningMode);
        tray.UpdateListeningOptions(library);
        tray.OffRequested += overlay.TurnRadioOff;
        tray.ModeRequested += ChangeListeningMode;
        tray.LeaveVehicleRequested += () =>
        {
            overlay.TurnRadioOff();
            ChangeListeningMode(RadioListeningMode.Portable);
        };
        tray.MuteRequested += () => ChangeMusicMute(library);
        tray.ControllerRequested += () => SaveListeningOptions(library.ListeningMode, library.MusicMuted,
            !library.ControllerEnabled, library.LocalVolume);
        tray.DiscoverRequested += DiscoverStation;
        tray.SpokenAudioRequested += OpenSpokenAudio;
    }

    private IReadOnlyList<RadioStation> GetVisibleStations(RadioLibrary library)
    {
        var stations = _standardStations.ToList();
        if (library.Discoveries.Contains("after-hours"))
            AppendBonus("after-hours", "After Hours", "circoloco-records-radio", "kaleidoscope-fm");
        if (library.Discoveries.Contains("island-relay"))
            AppendBonus("island-relay", "Island Relay", "radio-on-u", "radio-la-ola");
        if (library.ListeningMode == RadioListeningMode.Venue)
            AppendBonus("mudline", "Mudline FM", "back-country-radio", "stockyard-fm");
        return library.WithCustomStations(stations);

        void AppendBonus(string id, string name, string first, string second)
        {
            var catalog = _standardStations.Where(station => station.Id == first || station.Id == second)
                .SelectMany(station => station.TrackList.Take(10)).Distinct().ToArray();
            if (catalog.Length > 0) stations.Add(new RadioStation(id, name, stations.Count + 1, Tracks: catalog));
        }
    }

    private void ChangeListeningMode(RadioListeningMode mode)
    {
        if (_library is not { } library || library.ListeningMode == mode) return;
        var previousStation = _overlay?.SelectedStation.Id;
        if (SaveListeningOptions(mode, library.MusicMuted, library.ControllerEnabled, library.LocalVolume))
        {
            RefreshLibrary();
            if (_overlay?.SelectedStation.Id != previousStation) _overlay?.RefreshPlayback();
        }
    }

    private void ChangeMusicMute(RadioLibrary library)
    {
        if (SaveListeningOptions(library.ListeningMode, !library.MusicMuted, library.ControllerEnabled, library.LocalVolume)
            && _overlay?.SelectedStation.Kind == RadioStationKind.Music)
            _overlay.RefreshPlayback();
    }

    private bool SaveListeningOptions(RadioListeningMode mode, bool muted, bool controller, int volume)
    {
        if (_library is not { } library) return false;
        try
        {
            library.SetListeningOptions(mode, muted, controller, volume);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _trayHost?.SetPlaybackStatus("Listening settings could not be saved.");
            return false;
        }
        _trayHost?.UpdateListeningOptions(library);
        _controller?.SetEnabled(library.ControllerEnabled);
        _localAudio?.SetVolume(library.LocalVolume, library.ListeningMode);
        return true;
    }

    private void DiscoverStation(string id)
    {
        if (_library is not { ListeningMode: RadioListeningMode.Venue } library) return;
        try
        {
            library.DiscoverStation(id);
            _trayHost?.UpdateListeningOptions(library);
            RefreshLibrary();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _trayHost?.SetPlaybackStatus("The station discovery could not be saved.");
        }
    }

    private void OpenSpokenAudio()
    {
        if (_spokenAudioWindow is not null)
        {
            _spokenAudioWindow.Activate();
            return;
        }
        if (_library is not { } library || _localAudio is not { } audio) return;
        var window = _spokenAudioWindow = new SpokenAudioWindow(library, _standardStations,
            StartPodcastAsync, audio.PauseEpisode,
            channel =>
            {
                if (channel == _overlay?.SelectedStation.Id) _overlay.RefreshPlayback();
            },
            volume =>
            {
                if (!SaveListeningOptions(library.ListeningMode, library.MusicMuted, library.ControllerEnabled, volume))
                    throw new InvalidOperationException("The volume could not be saved.");
            });
        window.Closed += (_, _) => _spokenAudioWindow = null;
        window.Show();
    }

    private async Task StartPodcastAsync(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException("The recording is missing from this computer.");
        CancelPlaybackCommands();
        var request = _playbackRequest;
        await _playbackLock.WaitAsync();
        try
        {
            if (_exiting || request != _playbackRequest) return;
            await StopOwnedPlaybackAsync();
            _overlay?.RestorePlayback(null, null, false, "Podcast");
            _localAudio?.PlayEpisode(path);
        }
        finally
        {
            _playbackLock.Release();
        }
    }

    private async Task ChangeSpotifyDeviceAsync(SpotifyApiPlayback.SpotifyDevice device, CancellationToken cancellationToken)
    {
        if (_overlay is not { IsRadioOn: true, SelectedStation.Kind: RadioStationKind.Music } overlay
            || _library?.MusicMuted == true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SpotifyApiPlayback.SetDeviceAsync(device);
            return;
        }

        CancelPlaybackCommands();
        var request = _playbackRequest;
        await _playbackLock.WaitAsync(cancellationToken);
        try
        {
            if (_exiting || request != _playbackRequest) return;
            await StopOwnedPlaybackAsync();
            _lastPlaybackDevice = null;
            _lastTrackUri = null;
            await SpotifyApiPlayback.SetDeviceAsync(device);
        }
        finally
        {
            _playbackLock.Release();
        }

        if (request == _playbackRequest && overlay.IsRadioOn)
            await ApplyPlaybackRequestAsync(new RadioPlaybackRequestedEventArgs(overlay.SelectedStation, true, true, false),
                serviceRetries: 0, allowWhileSettingsOpen: true);
    }

    private void OnLocalAudioStatusChanged(RadioTrack? track, string message)
    {
        if (_overlay is { IsRadioOn: true, SelectedStation.Kind: RadioStationKind.Talk } overlay)
        {
            _playingTrack = track;
            overlay.ShowPlayback(overlay.SelectedStation, track, message);
        }
        _trayHost?.SetPlaybackStatus(track is null ? message : $"{message} · {track.Title}");
    }

    private void StartMusicCaptions(RadioStation station)
    {
        _playingStation = station;
        var timer = _captionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void UpdateCaption()
        {
            var track = _broadcast.GetCurrent(station, DateTimeOffset.UtcNow).Track;
            if (_playingTrack == track) return;
            _playingTrack = track;
            _overlay?.ShowPlayback(station, track, "Music muted");
            _trayHost?.SetPlaybackStatus($"Music muted · {station.DisplayName}");
        }
        timer.Tick += (_, _) => UpdateCaption();
        UpdateCaption();
        timer.Start();
    }

    private void StopMusicCaptions()
    {
        _captionTimer?.Stop();
        _captionTimer = null;
    }
}
