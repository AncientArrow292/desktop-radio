using System.Drawing;
using System.Diagnostics;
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

    internal void SetPlaybackStatus(string status) => _playbackStatus.Text = status;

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
        using var artwork = typeof(TrayHost).Assembly.GetManifestResourceStream("DesktopRadio.Tray.ico");
        if (artwork is not null)
        {
            using var icon = new Icon(artwork);
            ownsIcon = true;
            return (Icon)icon.Clone();
        }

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

