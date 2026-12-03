using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using GtaRadio.Core;

namespace GtaRadio.Mac;

internal sealed class App : Application
{
    private bool _connecting;
    private bool _quitting;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var data = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "data", "radio-manifest.json"));
            var stations = RadioManifestLoader.LoadStations(File.Exists(data) ? data : null);
            var radio = new RadioSession(new RadioSelectionState(stations));
            var selector = new SelectorWindow(radio);
            using var image = AssetLoader.Open(new Uri("avares://GtaRadio.Mac/Assets/Radio.png"));
            var menu = new NativeMenu();
            TrayIcon.SetIcons(this, new TrayIcons
            {
                new() { Icon = new WindowIcon(image), ToolTipText = "Desktop Radio", Menu = menu, IsVisible = true }
            });
            var status = new NativeMenuItem(radio.Status) { IsEnabled = false };
            var power = MenuItem("Turn radio on", radio.ToggleAsync);
            menu.Items.Add(status);
            menu.Items.Add(MenuItem("Open selector", () =>
            {
                selector.ShowSelector();
                return Task.CompletedTask;
            }));
            menu.Items.Add(power);
            menu.Items.Add(MenuItem("Previous station", () => radio.MoveAsync(-1)));
            menu.Items.Add(MenuItem("Next station", () => radio.MoveAsync(1)));
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(MenuItem("Connect Spotify…", () => ConnectAsync(selector)));
            menu.Items.Add(MenuItem("Quit Desktop Radio", async () =>
            {
                if (_quitting)
                {
                    return;
                }

                _quitting = true;
                await radio.TurnOffAsync();
                if (radio.Selection.IsRadioOn)
                {
                    _quitting = false;
                    selector.ShowSelector();
                    return;
                }

                selector.AllowClose = true;
                desktop.Shutdown();
            }));
            var trackTimer = new DispatcherTimer();
            void UpdatePollInterval()
            {
                var interval = TimeSpan.FromMilliseconds(radio.PollIntervalMs);
                if (trackTimer.Interval != interval)
                {
                    trackTimer.Interval = interval;
                }
            }

            radio.Changed += () =>
            {
                status.Header = radio.Status;
                power.Header = radio.Selection.IsRadioOn ? "Turn radio off" : "Turn radio on";
                UpdatePollInterval();
            };
            trackTimer.Tick += async (_, _) =>
            {
                await radio.RefreshTrackAsync();
                UpdatePollInterval();
            };
            UpdatePollInterval();
            trackTimer.Start();
            desktop.Exit += (_, _) => trackTimer.Stop();
            desktop.Startup += (_, _) => selector.ShowSelector();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task ConnectAsync(SelectorWindow selector)
    {
        if (_connecting || _quitting)
        {
            return;
        }

        _connecting = true;
        try
        {
            selector.ShowSelector();
            await new SpotifySetupWindow().ShowDialog(selector);
        }
        finally
        {
            _connecting = false;
        }
    }

    private static NativeMenuItem MenuItem(string label, Func<Task> action)
    {
        var item = new NativeMenuItem(label);
        item.Click += async (_, _) => await action();
        return item;
    }
}
