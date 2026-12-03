using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace GtaRadio.Mac;

internal sealed class SelectorWindow : Window
{
    private readonly RadioSession _radio;
    private readonly StackPanel _stations = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _station = new() { FontSize = 21, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _track = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _position = new() { TextAlignment = TextAlignment.Center, Opacity = 0.7 };
    private readonly Button _power = new() { HorizontalAlignment = HorizontalAlignment.Center };

    public SelectorWindow(RadioSession radio)
    {
        _radio = radio;
        Title = "Desktop Radio";
        Width = 628;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.Parse("#15191F"));
        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 8,
            Children = { _stations, _position, _station, _track, _power }
        };
        _power.Click += async (_, _) => await _radio.ToggleAsync();
        _radio.Changed += RenderSelection;
        Closing += (_, e) =>
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
        AddHandler(KeyDownEvent, OnSelectorKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        RenderSelection();
    }

    public bool AllowClose { get; set; }

    public void ShowSelector()
    {
        if (!IsVisible)
        {
            if (Screens.Primary is { } screen)
            {
                var area = screen.WorkingArea;
                Position = new PixelPoint(area.X + (area.Width - (int)(Width * screen.Scaling)) / 2,
                    area.Y + (int)(24 * screen.Scaling));
            }
            Show();
        }
        Activate();
        Focus();
    }

    private async void OnSelectorKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left:
                e.Handled = true;
                await _radio.MoveAsync(-1);
                break;
            case Key.Right:
                e.Handled = true;
                await _radio.MoveAsync(1);
                break;
            case Key.Escape:
                e.Handled = true;
                Hide();
                break;
        }
    }

    private void RenderSelection()
    {
        var selection = _radio.Selection;
        _stations.Children.Clear();
        for (var offset = -2; offset <= 2; offset++)
        {
            var delta = offset;
            var index = (selection.SelectedIndex + delta + selection.Stations.Count) % selection.Stations.Count;
            var tile = new Button
            {
                Content = new TextBlock
                {
                    Text = selection.Stations[index].DisplayName,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                },
                Width = 110,
                Height = 66,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse(delta == 0 ? "#215957" : "#252D37")),
            };
            tile.Click += async (_, _) =>
            {
                if (delta != 0)
                {
                    await _radio.MoveAsync(delta);
                }
            };
            _stations.Children.Add(tile);
        }
        _position.Text = $"{selection.SelectedIndex + 1} / {selection.Stations.Count}";
        _station.Text = selection.SelectedStation.DisplayName;
        _track.Text = _radio.Track is { } track ? $"{track.Title}\n{track.Artist}" : _radio.Status;
        _power.Content = selection.IsRadioOn ? "Turn off" : "Turn on";
    }
}
