using System.Drawing;
using System.Diagnostics;
using GtaRadio.Core;
using GtaRadio.Playback;
using Forms = System.Windows.Forms;

namespace GtaRadio.Windows;

public sealed class TrayHost : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _applicationIcon;
    private readonly bool _ownsApplicationIcon;
    private readonly Forms.ToolStripMenuItem _playbackStatus;
    private readonly Forms.ToolStripMenuItem _musicMuted;
    private readonly Forms.ToolStripMenuItem _controllerEnabled;
    private readonly Forms.ToolStripMenuItem _afterHours;
    private readonly Forms.ToolStripMenuItem _islandRelay;
    private readonly Dictionary<RadioListeningMode, Forms.ToolStripMenuItem> _modes = new();

    public TrayHost(bool selectorShortcutAvailable, bool powerShortcutAvailable)
    {
#if !PUBLIC_RELEASE
        StartupRegistration.TryEnableForPublishedBuild();
#endif

        _applicationIcon = LoadApplicationIcon(out _ownsApplicationIcon);

        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Open radio selector", null, (_, _) => ShowOverlayRequested?.Invoke(this, EventArgs.Empty));
        var hotkeyItem = _menu.Items.Add(selectorShortcutAvailable
            ? "Toggle selector: Ctrl + Shift + Alt + R"
            : "Selector shortcut unavailable: Ctrl + Shift + Alt + R");
        hotkeyItem.Enabled = false;
        if (!powerShortcutAvailable)
        {
            _menu.Items.Add("Radio power shortcut unavailable: Ctrl + Shift + Alt + O").Enabled = false;
        }
        _playbackStatus = new Forms.ToolStripMenuItem("Radio off") { Enabled = false };
        _menu.Items.Add(_playbackStatus);
        _menu.Items.Add("Turn radio off", null, (_, _) => OffRequested?.Invoke());
        var listening = new Forms.ToolStripMenuItem("Listening mode");
        AddMode(listening, "Vehicle", RadioListeningMode.Vehicle);
        AddMode(listening, "Parked · keep radio playing", RadioListeningMode.Parked);
        AddMode(listening, "Portable · headphones", RadioListeningMode.Portable);
        AddMode(listening, "Room radio", RadioListeningMode.Room);
        AddMode(listening, "Venue radio", RadioListeningMode.Venue);
        listening.DropDownItems.Add("Leave vehicle and turn radio off", null, (_, _) => LeaveVehicleRequested?.Invoke());
        _menu.Items.Add(listening);
        var posters = new Forms.ToolStripMenuItem("Venue posters");
        _afterHours = new Forms.ToolStripMenuItem("Read the After Hours poster", null, (_, _) => DiscoverRequested?.Invoke("after-hours"));
        _islandRelay = new Forms.ToolStripMenuItem("Read the Island Relay poster", null, (_, _) => DiscoverRequested?.Invoke("island-relay"));
        posters.DropDownItems.AddRange(new Forms.ToolStripItem[] { _afterHours, _islandRelay });
        _menu.Items.Add(posters);
        _musicMuted = new Forms.ToolStripMenuItem("Mute music and keep captions", null, (_, _) => MuteRequested?.Invoke());
        _controllerEnabled = new Forms.ToolStripMenuItem("Controller shortcuts", null, (_, _) => ControllerRequested?.Invoke());
        _menu.Items.Add(_musicMuted);
        _menu.Items.Add(_controllerEnabled);
        _menu.Items.Add("Spoken radio and podcasts", null, (_, _) => SpokenAudioRequested?.Invoke());
        _menu.Items.Add("Spotify settings", null, (_, _) => SpotifySettingsRequested?.Invoke(this, EventArgs.Empty));
        _menu.Items.Add("Radio library", null, (_, _) => LibraryRequested?.Invoke(this, EventArgs.Empty));
        _menu.Items.Add("Open Spotify", null, (_, _) => OpenSpotify());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _icon = new Forms.NotifyIcon
        {
            Icon = _applicationIcon,
            Text = App.DisplayName,
            Visible = true,
            ContextMenuStrip = _menu
        };
        _icon.DoubleClick += (_, _) => ShowOverlayRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ShowOverlayRequested;
    public event EventHandler? SpotifySettingsRequested;
    public event EventHandler? LibraryRequested;
    public event EventHandler? ExitRequested;
    internal event Action? OffRequested, LeaveVehicleRequested, MuteRequested, ControllerRequested, SpokenAudioRequested;
    internal event Action<RadioListeningMode>? ModeRequested;
    internal event Action<string>? DiscoverRequested;

    internal void SetPlaybackStatus(string status) => _playbackStatus.Text = status;

    internal void UpdateListeningOptions(RadioLibrary library)
    {
        foreach (var pair in _modes) pair.Value.Checked = library.ListeningMode == pair.Key;
        _musicMuted.Checked = library.MusicMuted;
        _controllerEnabled.Checked = library.ControllerEnabled;
        _afterHours.Checked = library.Discoveries.Contains("after-hours");
        _islandRelay.Checked = library.Discoveries.Contains("island-relay");
        _afterHours.Enabled = library.ListeningMode == RadioListeningMode.Venue && !_afterHours.Checked;
        _islandRelay.Enabled = library.ListeningMode == RadioListeningMode.Venue && !_islandRelay.Checked;
    }

    private void AddMode(Forms.ToolStripMenuItem menu, string label, RadioListeningMode mode)
    {
        var item = new Forms.ToolStripMenuItem(label, null, (_, _) => ModeRequested?.Invoke(mode));
        _modes.Add(mode, item);
        menu.DropDownItems.Add(item);
    }

    private void OpenSpotify()
    {
        if (SpotifyDesktopStartup.TryRestoreHiddenWindow())
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = "spotify:", UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            SetPlaybackStatus("The Spotify desktop app is unavailable.");
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();

        if (_ownsApplicationIcon)
        {
            _applicationIcon.Dispose();
        }
    }

    private static Icon LoadApplicationIcon(out bool ownsIcon)
    {
        using var process = Process.GetCurrentProcess();
        var processPath = process.MainModule?.FileName;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            try
            {
                var icon = Icon.ExtractAssociatedIcon(processPath);
                if (icon is not null)
                {
                    ownsIcon = true;
                    return icon;
                }
            }
            catch (Exception)
            {
                // The tray should still work if the executable icon cannot be read.
            }
        }

        ownsIcon = false;
        return SystemIcons.Application;
    }
}

