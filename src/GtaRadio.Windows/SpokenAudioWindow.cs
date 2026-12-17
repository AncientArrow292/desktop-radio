using System.IO;
using System.Windows;
using System.Windows.Controls;
using GtaRadio.Core;
using ComboBox = System.Windows.Controls.ComboBox;

namespace GtaRadio.Windows;

internal sealed class SpokenAudioWindow : Window
{
    private sealed class Shelf(string id, string name)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
    }
    private readonly RadioLibrary _library;
    private readonly ComboBox _channels;
    private readonly System.Windows.Controls.ListBox _files = new() { Height = 160, DisplayMemberPath = nameof(Recording.Title) };
    private readonly System.Windows.Controls.Button _play;
    private readonly System.Windows.Controls.Button _pause;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private sealed class Recording(string path)
    {
        public string Path { get; } = path;
        public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
    }

    internal SpokenAudioWindow(RadioLibrary library, IEnumerable<RadioStation> stations,
        Func<string, Task> playEpisode, Action pauseEpisode, Action<string> recordingsChanged, Action<int> volumeChanged)
    {
        _library = library;
        Title = "Spoken radio and podcasts";
        Width = 490;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var shelves = new[] { new Shelf(LocalSpokenPlayback.PodcastShelf, "Podcasts on demand") }
            .Concat(stations.Where(station => station.Kind == RadioStationKind.Talk)
                .Select(station => new Shelf(station.Id, station.DisplayName))).ToArray();
        _channels = new ComboBox { ItemsSource = shelves, DisplayMemberPath = nameof(Shelf.Name), Margin = new Thickness(0, 4, 0, 8) };
        _channels.SelectionChanged += (_, _) => Refresh();
        _play = Button("Play episode");
        _play.Click += async (_, _) =>
        {
            if (_files.SelectedItem is not Recording file) return;
            _play.IsEnabled = false;
            try
            {
                await playEpisode(file.Path);
                _status.Text = file.Title;
            }
            catch (Exception ex) { _status.Text = MessageFor(ex); }
            finally { _play.IsEnabled = IsPodcastShelf; }
        };
        _pause = Button("Pause episode");
        _pause.Click += (_, _) => pauseEpisode();
        var add = Button("Add recordings…");
        add.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Audio files|*.mp3;*.wav;*.m4a;*.aac;*.wma",
                Multiselect = true,
            };
            if (picker.ShowDialog(this) == true)
                ChangeRecordings(_library.LocalRecordings(Channel).Concat(picker.FileNames), recordingsChanged);
        };
        var remove = Button("Remove selected");
        remove.Click += (_, _) =>
        {
            if (_files.SelectedItem is Recording file)
                ChangeRecordings(_library.LocalRecordings(Channel).Where(path => path != file.Path), recordingsChanged);
        };
        var volume = new Slider { Minimum = 0, Maximum = 100, Value = library.LocalVolume, TickFrequency = 5 };
        var saveVolume = Button("Set volume");
        saveVolume.Click += (_, _) =>
        {
            try { volumeChanged((int)Math.Round(volume.Value)); _status.Text = "Local audio volume saved."; }
            catch (Exception ex) { _status.Text = MessageFor(ex); }
        };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "Add local spoken recordings. Talk stations play in rotation. Podcasts start when you select an episode.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(_channels);
        panel.Children.Add(_files);
        var libraryButtons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        foreach (var button in new[] { add, remove, _play, _pause }) libraryButtons.Children.Add(button);
        panel.Children.Add(libraryButtons);
        panel.Children.Add(new TextBlock { Text = "Local spoken audio volume", Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(volume);
        panel.Children.Add(saveVolume);
        panel.Children.Add(_status);
        Content = panel;
        _channels.SelectedIndex = 0;
    }

    private string Channel => (_channels.SelectedItem as Shelf)?.Id ?? LocalSpokenPlayback.PodcastShelf;
    private bool IsPodcastShelf => Channel == LocalSpokenPlayback.PodcastShelf;

    private void Refresh()
    {
        _files.ItemsSource = _library.LocalRecordings(Channel).Select(path => new Recording(path)).ToArray();
        _play.Visibility = _pause.Visibility = IsPodcastShelf ? Visibility.Visible : Visibility.Collapsed;
        _play.IsEnabled = IsPodcastShelf;
    }

    private void ChangeRecordings(IEnumerable<string> paths, Action<string> recordingsChanged)
    {
        try
        {
            var channel = Channel;
            _library.SetLocalRecordings(channel, paths);
            Refresh();
            recordingsChanged(channel);
            _status.Text = "Recordings saved.";
        }
        catch (Exception ex) { _status.Text = MessageFor(ex); }
    }

    private static string MessageFor(Exception error) =>
        error is InvalidOperationException or IOException or UnauthorizedAccessException
            ? error.Message : "Could not complete the request.";

    private static System.Windows.Controls.Button Button(string label) => new()
    {
        Content = label, Margin = new Thickness(0, 6, 6, 6), Padding = new Thickness(6, 4, 6, 4),
    };
}
