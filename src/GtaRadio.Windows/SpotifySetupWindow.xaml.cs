using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using GtaRadio.Playback;
using SpotifyDevice = GtaRadio.Playback.SpotifyApiPlayback.SpotifyDevice;

namespace GtaRadio.Windows;

internal partial class SpotifySetupWindow : Window
{
    private static readonly Regex ClientIdPattern = new(@"\A[0-9a-fA-F]{32}\z");
    private readonly Func<bool, Task<string?>> _beforeConnectionChange;
    private readonly Action _clearHistory;
    private readonly CancellationTokenSource _dialogLifetime = new();
    private bool _busy;
    internal Func<SpotifyDevice, CancellationToken, Task>? ChangePlaybackDeviceAsync { get; set; }

    public SpotifySetupWindow(Func<bool, Task<string?>> beforeConnectionChange, Action clearHistory)
    {
        _beforeConnectionChange = beforeConnectionChange;
        _clearHistory = clearHistory;
        InitializeComponent();
        RedirectField.Text = SpotifyApiPlayback.RedirectUri;
        ClientIdField.Text = SpotifyApiPlayback.SavedClientId ?? string.Empty;
        UpdateControls();
        Loaded += async (_, _) =>
        {
            if (SpotifyApiPlayback.HasConnection)
            {
                await RunAsync("Checking Spotify…", RefreshDevicesAsync);
            }
            else
            {
                ClientIdField.Focus();
            }
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _dialogLifetime.Cancel();
        base.OnClosed(e);
        if (!_busy)
        {
            _dialogLifetime.Dispose();
        }
    }

    private void OnClientIdChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (ConnectButton is not null)
        {
            ConnectButton.IsEnabled = !_busy && ClientIdPattern.IsMatch(ClientIdField.Text.Trim());
        }
    }

    private async void Connect(object sender, RoutedEventArgs e)
    {
        var id = ClientIdField.Text.Trim();
        if (!ClientIdPattern.IsMatch(id))
        {
            return;
        }

        await RunAsync("Complete sign-in in your browser.", async () =>
        {
            await _beforeConnectionChange(false);
            await SpotifyApiPlayback.ConnectClientAsync(id, _dialogLifetime.Token);
            return await RefreshDevicesAsync();
        });
    }

    private async void TestConnection(object sender, RoutedEventArgs e) =>
        await RunAsync("Checking Spotify…", RefreshDevicesAsync);

    private async void SaveDevice(object sender, RoutedEventArgs e)
    {
        if (DeviceField.SelectedItem is SpotifyDevice device && device.Id != SpotifyApiPlayback.PreferredDeviceId)
        {
            await RunAsync("Switching playback device…", async () =>
            {
                if (ChangePlaybackDeviceAsync is { } switchDevice)
                    await switchDevice(device, _dialogLifetime.Token);
                else
                {
                    await _beforeConnectionChange(false);
                    _dialogLifetime.Token.ThrowIfCancellationRequested();
                    await SpotifyApiPlayback.SetDeviceAsync(device);
                }
                return $"Playback device set to {SpotifyApiPlayback.PreferredDeviceName}.";
            });
        }
    }

    private async void Disconnect(object sender, RoutedEventArgs e) =>
        await RunAsync("Disconnecting Spotify…", async () =>
        {
            var pauseNote = await _beforeConnectionChange(true);
            _dialogLifetime.Token.ThrowIfCancellationRequested();
            _clearHistory();
            await SpotifyApiPlayback.DisconnectAsync();
            ClientIdField.Clear();
            DeviceField.ItemsSource = null;
            return "Spotify disconnected and listening history cleared on this computer." + pauseNote;
        });

    private void OpenPrivacyPolicy(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PRIVACY.txt");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            StatusLabel.Text = "The privacy policy is in PRIVACY.txt in the installation folder.";
        }
    }

    private async Task<string> RefreshDevicesAsync()
    {
        var devices = await SpotifyApiPlayback.GetDevicesAsync();
        _dialogLifetime.Token.ThrowIfCancellationRequested();
        var preferred = SpotifyApiPlayback.PreferredDeviceId;
        var list = new List<SpotifyDevice> { new() };
        list.AddRange(devices);
        var selected = list.FirstOrDefault(device => device.Id == preferred);
        if (selected is null && preferred is not null)
        {
            selected = new SpotifyDevice { Id = preferred, Name = SpotifyApiPlayback.PreferredDeviceName, Type = "offline" };
            list.Add(selected);
        }
        DeviceField.ItemsSource = list;
        DeviceField.SelectedItem = selected;
        return devices.Length == 0
            ? "Connection passed. Open Spotify to list available devices."
            : $"Connection passed. Spotify found {devices.Length} playback device(s).";
    }

    private async Task RunAsync(string message, Func<Task<string>> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        StatusLabel.Text = message;
        UpdateControls();
        try
        {
            var result = await action();
            if (!_dialogLifetime.IsCancellationRequested) StatusLabel.Text = result;
        }
        catch (OperationCanceledException) when (_dialogLifetime.IsCancellationRequested)
        {
            // The user closed the setup window.
        }
        catch (Exception ex)
        {
            if (!_dialogLifetime.IsCancellationRequested)
            {
                StatusLabel.Text = ex is InvalidOperationException ? ex.Message : "Spotify is unavailable. Check your connection and try again.";
            }
        }
        finally
        {
            _busy = false;
            if (_dialogLifetime.IsCancellationRequested) _dialogLifetime.Dispose();
            else UpdateControls();
        }
    }

    private void UpdateControls()
    {
        var connected = SpotifyApiPlayback.HasConnection;
        ConnectionLabel.Text = connected ? $"Connected · {SpotifyApiPlayback.PreferredDeviceName}" : "Spotify disconnected";
        ClientIdField.IsEnabled = !_busy;
        ConnectButton.IsEnabled = !_busy && ClientIdPattern.IsMatch(ClientIdField.Text.Trim());
        DeviceField.IsEnabled = !_busy && connected;
        SaveDeviceButton.IsEnabled = !_busy && connected && DeviceField.ItemsSource is not null;
        TestButton.IsEnabled = DisconnectButton.IsEnabled = !_busy && connected;
    }

    private void CopyRedirect(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(RedirectField.Text);
            StatusLabel.Text = "Redirect URI copied.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            RedirectField.SelectAll();
            RedirectField.Focus();
        }
    }

    private void OpenDashboard(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "https://developer.spotify.com/dashboard", UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            StatusLabel.Text = "Open developer.spotify.com/dashboard in your browser.";
        }
    }
}
