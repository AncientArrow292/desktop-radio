using System.Diagnostics;
using System.IO;
using System.Windows;
using GtaRadio.Core;

namespace GtaRadio.Windows;

internal partial class RadioLibraryWindow : Window
{
    private readonly RadioLibrary _library;
    private readonly RadioOverlayWindow _overlay;
    private readonly Func<IReadOnlyList<int>> _refresh;

    public RadioLibraryWindow(RadioLibrary library, RadioOverlayWindow overlay, Func<IReadOnlyList<int>> refresh)
    {
        _library = library;
        _overlay = overlay;
        _refresh = refresh;
        InitializeComponent();
        Shortcut.ItemsSource = RadioLibrary.ShortcutKeys;
        Station.ItemsSource = overlay.Stations;
        HistoryEnabled.IsChecked = library.HistoryEnabled;
        UpdateHistory();
        Activated += (_, _) =>
        {
            HistoryEnabled.IsChecked = library.HistoryEnabled;
            UpdateHistory();
        };
        Slot.ItemsSource = Enumerable.Range(1, RadioLibrary.PresetCount);
        Slot.SelectedIndex = 0;
    }

    private int CurrentSlot => (int)Slot.SelectedItem;

    private void PresetSlotChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Slot.SelectedItem is not int slot) return;
        var preset = _library.Presets.FirstOrDefault(item => item.Slot == slot);
        Station.SelectedItem = _overlay.Stations.FirstOrDefault(item => item.Id == preset?.StationId)
            ?? _overlay.SelectedStation;
        Shortcut.SelectedItem = preset?.Key ?? $"D{slot}";
    }

    private void SavePreset(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Station.SelectedItem is not RadioStation station || Shortcut.SelectedItem is not string key)
            return "Choose a station and shortcut.";
        _library.SetPreset(CurrentSlot, station.Id, key);
        return _refresh().Contains(CurrentSlot) ? "Preset saved. Windows reports that shortcut is unavailable." : "Preset saved.";
    });

    private void TunePreset(object sender, RoutedEventArgs e) => Run(() =>
    {
        var preset = _library.Presets.FirstOrDefault(item => item.Slot == CurrentSlot);
        if (preset is null) return "Save a station in this slot first.";
        _overlay.TunePreset(preset.StationId);
        return "Tuned to preset.";
    });

    private void ClearPreset(object sender, RoutedEventArgs e) => Run(() =>
    {
        _library.SetPreset(CurrentSlot, null, $"D{CurrentSlot}");
        _refresh();
        return "Preset cleared.";
    });

    private void AddStation(object sender, RoutedEventArgs e) => Run(() =>
    {
        _library.AddStation(StationName.Text, Songs.Text);
        UpdateStations();
        StationName.Clear();
        Songs.Clear();
        return "Station added to the selector.";
    });

    private void ImportStations(object sender, RoutedEventArgs e) => Run(() =>
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Desktop Radio station file (*.json)|*.json" };
        if (picker.ShowDialog(this) != true) return "";
        using var stream = File.OpenRead(picker.FileName);
        var count = _library.ImportStations(RadioLibrary.ReadStationFile(stream));
        UpdateStations();
        return $"Imported {count} station(s).";
    });

    private void ExportStations(object sender, RoutedEventArgs e) => Run(() =>
    {
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Desktop Radio station file (*.json)|*.json", FileName = "desktop-radio-stations.json" };
        if (picker.ShowDialog(this) != true) return "";
        File.WriteAllText(picker.FileName, _library.ExportStations(), new System.Text.UTF8Encoding(false));
        return "Custom station file saved.";
    });

    private void ChangeHistory(object sender, RoutedEventArgs e) => Run(() =>
    {
        _library.SetHistoryEnabled(HistoryEnabled.IsChecked == true);
        UpdateHistory();
        return _library.HistoryEnabled ? "Recently heard is on." : "Recently heard is off and its list is cleared.";
    });

    private void OpenTrack(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (History.SelectedItem is not RadioLibrary.HeardTrack track || RadioLibrary.SpotifyUrl(track.Uri) is not { } url)
            return "Choose a recent track.";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return "";
    });

    private void UpdateStations()
    {
        _refresh();
        Station.ItemsSource = _overlay.Stations;
        Station.SelectedItem = _overlay.SelectedStation;
    }

    private void UpdateHistory() => History.ItemsSource = _library.History.ToArray();
    private void RefreshHistory(object sender, RoutedEventArgs e) => UpdateHistory();

    private void Run(Func<string> action)
    {
        try { Status.Text = action(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Status.Text = ex.Message; }
    }
}
