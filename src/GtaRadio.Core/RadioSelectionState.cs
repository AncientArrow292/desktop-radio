using System;
using System.Collections.Generic;

namespace GtaRadio.Core;

public sealed class RadioSelectionState
{
    private IReadOnlyList<RadioStation> _stations;

    public RadioSelectionState(IReadOnlyList<RadioStation>? stations = null)
    {
        _stations = stations is { Count: > 0 } ? stations : RadioStationCatalog.All;
    }

    public int SelectedIndex { get; private set; }
    public bool IsRadioOn { get; private set; }
    public RadioStation SelectedStation => _stations[SelectedIndex];
    public IReadOnlyList<RadioStation> Stations => _stations;

    public void ReplaceStations(IReadOnlyList<RadioStation> stations)
    {
        if (stations.Count == 0) return;
        var id = SelectedStation.Id;
        _stations = stations;
        Select(id);
    }

    public bool Select(string id)
    {
        for (var index = 0; index < _stations.Count; index++)
        {
            if (_stations[index].Id == id)
            {
                SelectedIndex = index;
                return true;
            }
        }
        SelectedIndex = Math.Min(SelectedIndex, _stations.Count - 1);
        return false;
    }

    public void Move(int delta)
    {
        if (_stations.Count == 0)
        {
            return;
        }

        var next = (SelectedIndex + delta) % _stations.Count;
        if (next < 0)
        {
            next += _stations.Count;
        }

        SelectedIndex = next;
    }

    public void ToggleRadio() => IsRadioOn = !IsRadioOn;

    public void Restore(int selectedIndex, bool isRadioOn)
    {
        if (_stations.Count == 0)
        {
            SelectedIndex = 0;
            IsRadioOn = isRadioOn;
            return;
        }

        SelectedIndex = Math.Max(0, Math.Min(selectedIndex, _stations.Count - 1));
        IsRadioOn = isRadioOn;
    }
}

