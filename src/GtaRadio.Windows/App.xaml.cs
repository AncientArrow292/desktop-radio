using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows;
using GtaRadio.Core;
using GtaRadio.Playback;

namespace GtaRadio.Windows;

public partial class App : System.Windows.Application
{
#if PUBLIC_RELEASE
    public const string DisplayName = "Desktop Radio";
#else
    public const string DisplayName = "GTA VI Radio";
#endif

    private static readonly TimeSpan TuningDelay = TimeSpan.FromMilliseconds(150);
    private const int SpotifyServiceRetryLimit = 3;
    private TrayHost? _trayHost;
    private RadioOverlayWindow? _overlay;
    private GlobalInputController? _globalInput;
    private Mutex? _singleInstance;
    private EventWaitHandle? _exitSignal;
    private RegisteredWaitHandle? _exitWatcher;
    private bool _exiting;
    private bool _spotifySettingsOpen;
    private RadioLibrary? _library;
    private RadioLibraryWindow? _libraryWindow;
    private System.Windows.Threading.DispatcherTimer? _retryTimer;
    private bool _waitingForNetwork;
    private int _networkLossRevision;
    private readonly SemaphoreSlim _playbackLock = new(1);
    private int _playbackRequest;
    private CancellationTokenSource? _pendingStart;
    private string? _playbackDevice;
    private (string Id, bool IsLocalDesktop)? _lastPlaybackDevice;
    private string? _lastTrackUri;
    private RadioTrack? _playingTrack;
    private RadioStation? _playingStation;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var restarting = e.Args.Any(argument => string.Equals(argument, "--restart", StringComparison.OrdinalIgnoreCase));
        var ownsRestart = false;
        using var restartLock = restarting ? new Mutex(true, RadioRestart.RestartMutexName, out ownsRestart) : null;
        if (restarting && !ownsRestart)
        {
            Shutdown();
            return;
        }

        try
        {
            if (restarting)
            {
                await RadioRestart.ClosePreviousInstancesAsync();
            }

            _singleInstance = new Mutex(true, "GtaRadio.Windows.SingleInstance", out var isFirstInstance);
            if (!isFirstInstance)
            {
                Shutdown();
                return;
            }

            InitializeRadio(e.Args);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                ex is InvalidOperationException ? ex.Message : DisplayName + " could not finish starting.",
                DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
        finally
        {
            if (ownsRestart)
            {
                restartLock!.ReleaseMutex();
            }
        }
    }

    private void InitializeRadio(string[] arguments)
    {
        _overlay = new RadioOverlayWindow();
        _library = new RadioLibrary(SpotifyApiPlayback.LocalDataDirectory);
        _overlay.PlaybackRequested += OnPlaybackRequested;
        _globalInput = new GlobalInputController(_overlay);
        _trayHost = new TrayHost(_globalInput.SelectorAvailable, _globalInput.PowerAvailable);
        _trayHost.ShowOverlayRequested += (_, _) => _overlay.OpenFromTray();
        _trayHost.SpotifySettingsRequested += (_, _) => ShowSpotifySettings();
        _trayHost.LibraryRequested += (_, _) => OpenLibrary();
        _trayHost.ExitRequested += (_, _) => RequestExit();
        InitializeListening(_library, _overlay, _trayHost);
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        SpotifyDesktopStartup.TryHideMinimizedWindow();
        RefreshLibrary();
        try
        {
            if (_library.MarkSetupSeen() && !SpotifyApiPlayback.HasConnection)
                Dispatcher.BeginInvoke(new Action(ShowSpotifySettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }

        using var process = Process.GetCurrentProcess();
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, RadioRestart.ExitSignalName(process.Id));
        _exitWatcher = ThreadPool.RegisterWaitForSingleObject(
            _exitSignal, (_, _) => Dispatcher.BeginInvoke(new Action(RequestExit)), null, Timeout.Infinite, executeOnlyOnce: false);

        if (arguments.Any(argument => string.Equals(argument, "--open", StringComparison.OrdinalIgnoreCase)))
        {
            _overlay.AllowsTransparency = false;
            _overlay.WindowStyle = WindowStyle.SingleBorderWindow;
            _overlay.ShowActivated = true;
            _overlay.ShowInTaskbar = true;
            _overlay.Topmost = false;
            _overlay.Background = System.Windows.Media.Brushes.MidnightBlue;
            _overlay.OpenFromTray();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        CancelRetry();
        _exitWatcher?.Unregister(null);
        _exitSignal?.Dispose();
        _pendingStart?.Cancel();
        _stationPlayback?.Cancel();
        _stationWarmup?.Cancel();
        StopMusicCaptions();
        _localAudio?.Dispose();
        _controller?.Dispose();
        _globalInput?.Dispose();
        _trayHost?.Dispose();
        _overlay?.Close();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void ShowSpotifySettings()
    {
        if (_spotifySettingsOpen || _exiting || _library is not { } library)
        {
            return;
        }

        _spotifySettingsOpen = true;
        try
        {
            new SpotifySetupWindow(StopForSpotifySettingsAsync, () => library.SetHistoryEnabled(false))
            {
                ChangePlaybackDeviceAsync = ChangeSpotifyDeviceAsync,
            }.ShowDialog();
        }
        finally
        {
            _spotifySettingsOpen = false;
        }
    }

    private IReadOnlyList<int> RefreshLibrary()
    {
        if (_overlay is null || _globalInput is null || _library is null) return Array.Empty<int>();
        _overlay.ReplaceStations(GetVisibleStations(_library));
        return _globalInput.SetPresets(_library.Presets);
    }

    private void OpenLibrary()
    {
        if (_libraryWindow is not null)
        {
            _libraryWindow.Activate();
            return;
        }
        if (_library is null || _overlay is null || _exiting) return;
        var window = _libraryWindow = new RadioLibraryWindow(_library, _overlay, RefreshLibrary);
        window.Closed += (_, _) => _libraryWindow = null;
        window.Show();
    }

    private void RememberTrack(SpotifyApiPlayback.SpotifyTrack track)
    {
        try { _library?.RememberTrack(track.Uri, track.Track); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
    }

    private async Task<string?> StopForSpotifySettingsAsync(bool disconnecting)
    {
        CancelPlaybackCommands();
        await _playbackLock.WaitAsync();
        try
        {
            string? pauseNote = null;
            try
            {
                await StopOwnedPlaybackAsync();
            }
            catch when (disconnecting)
            {
                ClearPlayback();
                pauseNote = " Spotify could not confirm the audio paused.";
            }
            _preparedStations.Clear();
            _localAudio?.Stop();
            _lastPlaybackDevice = null;
            _lastTrackUri = null;
            _overlay?.RestorePlayback(null, null, false, "Radio off");
            _trayHost?.SetPlaybackStatus("Radio off");
            return pauseNote;
        }
        finally
        {
            _playbackLock.Release();
        }
    }

    private void CancelPlaybackCommands()
    {
        CancelRetry();
        _playbackRequest++;
        _pendingStart?.Cancel();
        _stationPlayback?.Cancel();
        _stationWarmup?.Cancel();
        StopMusicCaptions();
    }

    private async Task StopOwnedPlaybackAsync()
    {
        if (_playbackDevice is { } device && _playingQueue is { } queue)
        {
            await SpotifyApiPlayback.PauseOwnedPlaybackAsync(device, queue);
        }
        ClearPlayback();
    }

    private async void RequestExit()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        CancelPlaybackCommands();
        _localAudio?.Stop();
        _trayHost?.SetPlaybackStatus("Stopping radio…");

        // A play request that Spotify accepted can still be returning its device ID.
        await _playbackLock.WaitAsync();
        try
        {
            await StopOwnedPlaybackAsync();
        }
        catch (Exception)
        {
            _exiting = false;
            _trayHost?.SetPlaybackStatus("Spotify could not be paused. Choose Exit to try again.");
            return;
        }
        finally
        {
            _playbackLock.Release();
        }

        Shutdown();
    }

    private async void OnPlaybackRequested(object? sender, RadioPlaybackRequestedEventArgs e) =>
        await ApplyPlaybackRequestAsync(e, serviceRetries: 0);

    private async Task ApplyPlaybackRequestAsync(RadioPlaybackRequestedEventArgs e, int serviceRetries, int networkRetries = 0,
        bool allowWhileSettingsOpen = false)
    {
        if (_exiting)
        {
            return;
        }
        if (_spotifySettingsOpen && !allowWhileSettingsOpen && e.IsRadioOn
            && e.Station.Kind == RadioStationKind.Music && _library?.MusicMuted != true)
        {
            _overlay?.RestorePlayback(_playingStation, _playingTrack, _playingTrack is not null || _retryTimer is not null,
                "Spotify settings is open");
            return;
        }

        var turnOn = e.IsRadioOn;
        var startFresh = e.StartFresh;
        CancelRetry();
        var request = ++_playbackRequest;
        _pendingStart?.Cancel();
        StopMusicCaptions();
        if (!turnOn) _stationPlayback?.Cancel();
        if (!turnOn || startFresh || _playingStation?.Id != e.Station.Id)
        {
            _stationWarmup?.Cancel();
        }
        using var start = turnOn ? new CancellationTokenSource() : null;
        _pendingStart = start;
        await _playbackLock.WaitAsync();
        try
        {
            if (request != _playbackRequest)
            {
                return;
            }

            if (!turnOn)
            {
                _localAudio?.Stop();
                await PauseRadioAsync();
                ClearPlayback();
                _lastPlaybackDevice = null;
                _lastTrackUri = null;
            }
            else if (startFresh || _playingStation?.Id != e.Station.Id)
            {
                _localAudio?.Stop();
                if (e.Station.Kind == RadioStationKind.Talk || _library?.MusicMuted == true)
                {
                    await StopOwnedPlaybackAsync();
                    start!.Token.ThrowIfCancellationRequested();
                    _playingStation = e.Station;
                    if (e.Station.Kind == RadioStationKind.Talk)
                    {
                        _overlay?.ShowPlayback(e.Station, null, "Tuning spoken radio…");
                        if (_library is { } library) _localAudio?.TuneTalk(e.Station, library.LocalRecordings(e.Station.Id));
                    }
                    else if (e.Station.TrackList.Count != 0)
                    {
                        StartMusicCaptions(e.Station);
                    }
                    return;
                }
                var tuning = SpotifyApiPlayback.HasConnection && SpotifyApiPlayback.PreferredDeviceId is null && !SpotifyDesktopStartup.IsRunning()
                    ? "Opening Spotify…" : $"Tuning {e.Station.DisplayName}…";
                _trayHost?.SetPlaybackStatus(tuning);
                _overlay?.ShowPlayback(null, null, tuning);
                if (e.Station.TrackList.Count == 0)
                {
                    await PauseForTuneAsync(allowTuningGap: false, start!.Token);
                }
                else
                {
                    var (airing, position) = _broadcast.GetCurrent(e.Station, DateTimeOffset.UtcNow);
                    _preparedStations.TryGetValue(e.Station.Id, out var preparedTracks);
                    if (preparedTracks?[0].CatalogTrack != airing) preparedTracks = null;

                    var readyToStart = PauseForTuneAsync(!startFresh || _playbackDevice is not null, start!.Token);
                    var playback = await SpotifyApiPlayback.PlayStationAsync(
                        e.Station, null, preparedTracks, position, _lastPlaybackDevice, readyToStart, start.Token,
                        recoveringConnection: networkRetries > 0, startWith: airing);
                    _preparedStations.Remove(e.Station.Id);
                    _playbackDevice = playback.DeviceId;
                    _lastPlaybackDevice = (playback.DeviceId, playback.IsLocalDesktop);
                    _lastTrackUri = playback.Tracks[0].Uri;
                    _playingStation = e.Station;
                    _playingTrack = playback.Tracks[0].Track;
                    RememberTrack(playback.Tracks[0]);
                    _playingQueue = playback.Tracks;
                    LearnBroadcastDurations(playback.Tracks);
                    _broadcast.Observe(e.Station, playback.Tracks[0].CatalogTrack, playback.PositionMs, DateTimeOffset.UtcNow);
                    if (!_exiting)
                    {
                        var session = _stationPlayback = new CancellationTokenSource();
                        _ = FollowStationAsync(e.Station, playback.DeviceId, playback.Tracks, playback.PositionMs, session);
                    }
                    if (request == _playbackRequest)
                    {
                        var warmup = _stationWarmup = new CancellationTokenSource();
                        _ = WarmNearbyStationsAsync(e.Station, warmup);
                    }
                }
            }

            if (request == _playbackRequest)
            {
                _overlay?.ShowPlayback(_playingStation, _playingTrack);
                _trayHost?.SetPlaybackStatus(turnOn ? $"Radio on · {e.Station.DisplayName}" : "Radio off");
            }
        }
        catch (OperationCanceledException) when (start?.IsCancellationRequested == true)
        {
            // A newer radio command replaced this start while Spotify was preparing.
        }
        catch (Exception ex)
        {
            if (request == _playbackRequest)
            {
                var message = ex is InvalidOperationException ? ex.Message : "Spotify is unavailable. Try again.";
                var retry = turnOn ? ex as SpotifyRateLimitException : null;
                int? retryDelayMs = retry?.RetryDelayMs;
                var waitingForNetwork = turnOn && IsConnectionFailure(ex);
                if (waitingForNetwork || (turnOn && networkRetries > 0 && ex is SpotifyDeviceUnavailableException))
                {
                    _stationPlayback?.Cancel();
                    retryDelayMs = NextConnectionRetryMs(networkRetries);
                    networkRetries = Math.Min(networkRetries + 1, 5);
                    message = waitingForNetwork ? ReconnectingStatus : "Waiting for the Spotify playback device to come back…";
                }
                else if (!turnOn && IsConnectionFailure(ex))
                {
                    ClearPlayback();
                    _lastPlaybackDevice = null;
                    _lastTrackUri = null;
                    message = "Radio off. Spotify could not confirm that playback paused.";
                }
                if (turnOn && ex is SpotifyServiceUnavailableException service)
                {
                    if (serviceRetries < SpotifyServiceRetryLimit)
                    {
                        retryDelayMs = service.RetryDelayMs(serviceRetries++);
                        message += $" Retrying at {DateTimeOffset.Now.AddMilliseconds(retryDelayMs.Value):h:mm:ss tt}.";
                    }
                    else
                    {
                        message += " Try again later.";
                    }
                }
                if (ex is SpotifyQuotaExceededException) _stationPlayback?.Cancel();
                var isRadioOn = _playingTrack is not null || (turnOn && !startFresh) || retryDelayMs is not null;
                _overlay?.RestorePlayback(_playingStation, _playingTrack, isRadioOn, message, keepSelection: retryDelayMs is not null);
                _trayHost?.SetPlaybackStatus(message);
                if (retryDelayMs is int delay)
                    ScheduleRetry(e, request, delay, serviceRetries, networkRetries, waitingForNetwork);
            }
        }
        finally
        {
            if (ReferenceEquals(_pendingStart, start))
            {
                _pendingStart = null;
            }

            _playbackLock.Release();
        }
    }

    private void CancelRetry()
    {
        _retryTimer?.Stop();
        _retryTimer = null;
        _waitingForNetwork = false;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(() => HandleNetworkAvailability(e.IsAvailable)));

    private void HandleNetworkAvailability(bool available)
    {
        if (!available) _networkLossRevision++;
        else if (_waitingForNetwork && _retryTimer is { } timer)
            timer.Interval = TimeSpan.FromMilliseconds(300);
    }

    private void ScheduleRetry(RadioPlaybackRequestedEventArgs request, int revision, int delayMs, int serviceRetries,
        int networkRetries = 0, bool waitingForNetwork = false)
    {
        _waitingForNetwork = waitingForNetwork;
        var timer = _retryTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(delayMs),
        };
        timer.Tick += async (_, _) =>
        {
            if (_spotifySettingsOpen && !_exiting && revision == _playbackRequest)
            {
                timer.Interval = TimeSpan.FromSeconds(2);
                return;
            }
            timer.Stop();
            if (!ReferenceEquals(_retryTimer, timer)) return;
            _retryTimer = null;
            _waitingForNetwork = false;
            if (revision == _playbackRequest && !_exiting) await ApplyPlaybackRequestAsync(request, serviceRetries, networkRetries);
        };
        timer.Start();
    }

    private const string ReconnectingStatus = "Connection to Spotify lost. Reconnecting automatically…";
    private static bool IsConnectionFailure(Exception error) => error is HttpRequestException or OperationCanceledException;
    private static int NextConnectionRetryMs(int retries) => Math.Min(30_000, 3000 << Math.Min(retries, 4));

    private async Task PauseRadioAsync()
    {
        if (_playbackDevice is null)
        {
            return;
        }

        await SpotifyApiPlayback.PauseAsync(_playbackDevice);
        ClearPlayback();
    }

    private void ClearPlayback()
    {
        _stationPlayback?.Cancel();
        _stationPlayback = null;
        _playbackDevice = null;
        _playingStation = null;
        _playingTrack = null;
        _playingQueue = null;
    }
}

