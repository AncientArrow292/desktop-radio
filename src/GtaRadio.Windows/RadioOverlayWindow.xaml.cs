using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using GtaRadio.Core;
using Forms = System.Windows.Forms;

namespace GtaRadio.Windows;

public partial class RadioOverlayWindow : Window
{
    private readonly RadioSelectionState _state;
    private readonly DispatcherTimer _openTimer;
    private readonly DispatcherTimer _closeTimer;
    private bool _sessionActive;
    private bool _openedByShortcut;
    private IntPtr _anchorWindow;
    private int _sessionStartIndex;
    private RadioStation? _playingStation;
    private RadioTrack? _playingTrack;
    private string? _playbackMessage;

    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const int ExtendedStyleIndex = -20;
    private const int NoActivateStyle = 0x08000000;
    private static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan FadeInTime = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(55);
    private static readonly TimeSpan FadeOutTime = TimeSpan.FromMilliseconds(165);

    public RadioOverlayWindow()
    {
        InitializeComponent();
        _openTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = OpenDelay };
        _openTimer.Tick += (_, _) =>
        {
            _openTimer.Stop();
            ShowSelector();
        };
        _closeTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = CloseDelay + FadeOutTime };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            HideSelector();
        };
        _state = new RadioSelectionState(RadioManifestLoader.LoadStations());
        StationPosition.Maximum = _state.Stations.Count;
        for (var index = 0; index < _state.Stations.Count; index++)
        {
            if (string.Equals(_state.Stations[index].Id, "flash-fm", StringComparison.OrdinalIgnoreCase))
            {
                _state.Move(index);
                break;
            }
        }

        Refresh();
    }

    public bool IsSessionActive => _sessionActive;
    internal bool IsRadioOn => _state.IsRadioOn;
    internal IReadOnlyList<RadioStation> Stations => _state.Stations;
    internal RadioStation SelectedStation => _state.SelectedStation;

    internal void ReplaceStations(IReadOnlyList<RadioStation> stations)
    {
        _state.ReplaceStations(stations);
        StationPosition.Maximum = _state.Stations.Count;
        Refresh();
    }

    internal void TunePreset(string stationId)
    {
        var previous = _state.SelectedIndex;
        if (!_state.Select(stationId)) return;
        if (!_state.IsRadioOn)
        {
            _state.ToggleRadio();
            RequestPlayback(startFresh: true);
        }
        else if (_state.SelectedIndex != previous)
        {
            RequestPlayback(isBrowsing: true);
        }
    }

    internal void TurnRadioOff()
    {
        if (_state.IsRadioOn) ToggleRadioFromShortcut();
    }

    internal void RefreshPlayback()
    {
        if (_state.IsRadioOn) RequestPlayback(startFresh: true);
    }

    public event EventHandler<RadioPlaybackRequestedEventArgs>? PlaybackRequested;
    internal event EventHandler? SessionChanged;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (AllowsTransparency)
        {
            var handle = new WindowInteropHelper(this).Handle;
            // Only the painted controls receive clicks. They never take keyboard focus.
            SetWindowLong(handle, ExtendedStyleIndex, GetWindowLong(handle, ExtendedStyleIndex) | NoActivateStyle);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _openTimer.Stop();
        _closeTimer.Stop();
        if (_sessionActive)
        {
            SetSessionActive(false);
        }
        base.OnClosed(e);
    }

    public void OpenFromTray()
    {
        BeginSession(GetForegroundWindow(), fromShortcut: false);
    }

    internal void ToggleSelectorFromShortcut(IntPtr foregroundWindow)
    {
        if (_sessionActive)
        {
            CommitSession();
        }
        else
        {
            BeginSession(foregroundWindow, fromShortcut: true);
        }
    }

    private void BeginSession(IntPtr anchorWindow, bool fromShortcut)
    {
        if (_sessionActive)
        {
            return;
        }

        _closeTimer.Stop();
        if (!IsVisible)
        {
            _anchorWindow = anchorWindow;
        }

        _sessionStartIndex = _state.SelectedIndex;
        SetSessionActive(true);
        _openedByShortcut = fromShortcut;

        Refresh();

        if (IsVisible)
        {
            AnimateSurface(1, FadeInTime);
        }
        else if (fromShortcut)
        {
            _openTimer.Start();
        }
        else
        {
            ShowSelector();
        }
    }

    private void ShowSelector()
    {
        if (!_sessionActive)
        {
            return;
        }

        var workingArea = GetActiveScreen().WorkingArea;
        RadioSurface.Opacity = 0;
        Show();
        var handle = new WindowInteropHelper(this).Handle;
        SetWindowPos(handle, IntPtr.Zero, workingArea.Left, workingArea.Top,
            workingArea.Width, workingArea.Height, SwpNoActivate | SwpNoZOrder);
        if (AllowsTransparency)
        {
            DesktopBackdrop.SetBlur(handle, enabled: true);
        }
        else
        {
            Activate();
            Focus();
        }
        AnimateSurface(1, FadeInTime);
    }

    public void MoveSelection(int delta)
    {
        if (!_sessionActive)
        {
            return;
        }

        SelectStation(delta);
    }

    internal void MoveSelectionFromShortcut(int delta) => SelectStation(delta);

    private void SelectStation(int delta)
    {
        var previousIndex = _state.SelectedIndex;
        _state.Move(delta);
        if (_state.IsRadioOn && _state.SelectedIndex != previousIndex)
        {
            RequestPlayback(isBrowsing: true);
        }
        else
        {
            Refresh();
        }
    }

    public void ToggleRadioFromShortcut()
    {
        _state.ToggleRadio();
        RequestPlayback(startFresh: _state.IsRadioOn);
    }

    public void CommitSession()
    {
        if (!_sessionActive)
        {
            return;
        }

        SetSessionActive(false);
        CloseSelector();
    }

    public void CancelSession()
    {
        if (!_sessionActive)
        {
            return;
        }

        var stationChanged = _state.SelectedIndex != _sessionStartIndex;
        _state.Restore(_sessionStartIndex, _state.IsRadioOn);
        SetSessionActive(false);
        CloseSelector();
        if (stationChanged && _state.IsRadioOn)
        {
            RequestPlayback();
        }
        else
        {
            Refresh();
        }
    }

    internal void ShowPlayback(RadioStation? station, RadioTrack? track, string? message = null)
    {
        _playingStation = station;
        _playingTrack = track;
        _playbackMessage = message;
        Refresh();
    }

    internal void RestorePlayback(RadioStation? station, RadioTrack? track, bool isRadioOn, string message, bool keepSelection = false)
    {
        var index = _state.SelectedIndex;
        if (station is not null)
        {
            for (var i = 0; i < _state.Stations.Count; i++)
            {
                if (_state.Stations[i].Id == station.Id)
                {
                    index = i;
                    break;
                }
            }
        }

        _state.Restore(_sessionActive || keepSelection ? _state.SelectedIndex : index, isRadioOn);
        ShowPlayback(station, track, message);
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case System.Windows.Input.Key.Left:
                MoveSelection(-1);
                break;
            case System.Windows.Input.Key.Right:
                MoveSelection(1);
                break;
            case System.Windows.Input.Key.Enter:
                CommitSession();
                break;
            case System.Windows.Input.Key.Space when _sessionActive && !e.IsRepeat:
                ToggleRadioFromShortcut();
                break;
            case System.Windows.Input.Key.Escape:
                CancelSession();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void StationTileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { DataContext: StationTileViewModel tile })
        {
            MoveSelection(tile.Offset);
            if (!_openedByShortcut)
            {
                CommitSession();
            }
        }
    }

    private void PreviousStationClicked(object sender, RoutedEventArgs e) => MoveSelection(-1);

    private void NextStationClicked(object sender, RoutedEventArgs e) => MoveSelection(1);

    private void PowerClicked(object sender, RoutedEventArgs e)
    {
        if (_sessionActive)
        {
            ToggleRadioFromShortcut();
        }
    }

    private void Refresh()
    {
        var count = _state.Stations.Count;
        var visibleStations = Enumerable.Range(-2, 5)
            .Select(offset =>
            {
                var index = ((_state.SelectedIndex + offset) % count + count) % count;
                return new StationTileViewModel(
                    _state.Stations[index],
                    offset);
            })
            .ToList();

        StationItems.ItemsSource = visibleStations;
        StationPosition.Value = _state.SelectedIndex + 1;
        var station = _state.SelectedStation;
        StationName.Text = station.DisplayName.ToUpperInvariant();
        var track = _state.IsRadioOn && _playingStation?.Id == station.Id ? _playingTrack : null;
        var status = _state.IsRadioOn
            ? station.TrackList.Count == 0 ? "No Spotify tracks listed" : "Waiting for playback"
            : "Radio off";
        TrackName.Text = (track?.Title ?? status).ToUpperInvariant();
        TrackName.Visibility = track is not null || _playbackMessage is null ? Visibility.Visible : Visibility.Collapsed;
        ArtistName.Text = track?.Artist.ToUpperInvariant() ?? string.Empty;
        PlaybackNote.Text = _playbackMessage ?? string.Empty;
        PlaybackNote.Visibility = _playbackMessage is null ? Visibility.Collapsed : Visibility.Visible;
        RadioStatus.Content = _state.IsRadioOn ? "TURN OFF" : "TURN ON";
    }

    private void RequestPlayback(bool startFresh = false, bool isBrowsing = false)
    {
        _playbackMessage = isBrowsing ? "Tuning…" : null;
        Refresh();
        PlaybackRequested?.Invoke(this, new RadioPlaybackRequestedEventArgs(
            _state.SelectedStation, _state.IsRadioOn, startFresh, isBrowsing));
    }

    private Forms.Screen GetActiveScreen()
    {
        try
        {
            return _anchorWindow != IntPtr.Zero
                ? Forms.Screen.FromHandle(_anchorWindow)
                : Forms.Screen.FromPoint(Forms.Cursor.Position);
        }
        catch (ArgumentException)
        {
            return Forms.Screen.FromPoint(Forms.Cursor.Position);
        }
    }

    private void SetSessionActive(bool active)
    {
        _sessionActive = active;
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CloseSelector()
    {
        _openTimer.Stop();
        if (!IsVisible)
        {
            _anchorWindow = IntPtr.Zero;
            return;
        }

        AnimateSurface(0, FadeOutTime, CloseDelay);
        _closeTimer.Start();
    }

    private void AnimateSurface(double opacity, TimeSpan duration, TimeSpan? delay = null)
    {
        var currentOpacity = RadioSurface.Opacity;
        RadioSurface.BeginAnimation(OpacityProperty, null);
        RadioSurface.Opacity = currentOpacity;
        RadioSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(currentOpacity, opacity, duration)
        {
            BeginTime = delay ?? TimeSpan.Zero,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void HideSelector()
    {
        Hide();
        if (AllowsTransparency)
        {
            DesktopBackdrop.SetBlur(new WindowInteropHelper(this).Handle, enabled: false);
        }
        RadioSurface.BeginAnimation(OpacityProperty, null);
        _anchorWindow = IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

}

public sealed class RadioPlaybackRequestedEventArgs : EventArgs
{
    public RadioPlaybackRequestedEventArgs(RadioStation station, bool isRadioOn, bool startFresh, bool isBrowsing)
    {
        Station = station;
        IsRadioOn = isRadioOn;
        StartFresh = startFresh;
        IsBrowsing = isBrowsing;
    }

    public RadioStation Station { get; }
    public bool IsRadioOn { get; }
    public bool StartFresh { get; }
    public bool IsBrowsing { get; }
}

public sealed class StationTileViewModel
{
    private static readonly (byte R, byte G, byte B)[] AccentPalette =
    {
        (226, 104, 82),
        (232, 174, 76),
        (104, 178, 213),
        (206, 95, 173),
        (129, 199, 111),
        (231, 125, 54)
    };

    public StationTileViewModel(RadioStation station, int offset)
    {
        DisplayName = station.DisplayName;
        Offset = offset;
        ArtworkSource = FindArtwork(station);
        var color = AccentPalette[Math.Max(0, station.Order - 1) % AccentPalette.Length];
        var needsLightBacking = HasArtwork && station.Id is "afrobank-fm" or "symphony-fm" or "worldwide-fm";
        var start = needsLightBacking
            ? System.Windows.Media.Color.FromRgb(234, 222, 207)
            : System.Windows.Media.Color.FromRgb((byte)(color.R * 0.55), (byte)(color.G * 0.55), (byte)(color.B * 0.55));
        var end = needsLightBacking
            ? System.Windows.Media.Color.FromRgb(176, 162, 186)
            : System.Windows.Media.Color.FromRgb(30, 24, 45);
        CoverBackground = new LinearGradientBrush(start, end, 52);
        CoverBackground.Freeze();
    }

    public string DisplayName { get; }
    public string TileLabel => DisplayName.ToUpperInvariant();
    public int Offset { get; }
    public bool IsSelected => Offset == 0;
    public bool HasArtwork => ArtworkSource is not null;
    public string? ArtworkSource { get; }
    public System.Windows.Media.Brush CoverBackground { get; }

    private static string? FindArtwork(RadioStation station)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gta6Radio", "station-art");
        foreach (var extension in new[] { ".png", ".jpg" })
        {
            var file = Path.Combine(directory, station.Id + extension);
            if (File.Exists(file))
            {
                return new Uri(file).AbsoluteUri;
            }
        }

#if PUBLIC_RELEASE
        return null;
#else
        return string.IsNullOrWhiteSpace(station.ArtworkPath)
            ? null
            : $"/GtaRadio.Windows;component/assets/{station.ArtworkPath!.Replace('\\', '/')}";
#endif
    }
}

