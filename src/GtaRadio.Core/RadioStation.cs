namespace GtaRadio.Core;

public enum RadioStationKind
{
    Music,
    Talk
}

public sealed record RadioTrack(string Artist, string Title);

public sealed record RadioStation(
    string Id,
    string DisplayName,
    int Order,
    RadioStationKind Kind = RadioStationKind.Music,
    IReadOnlyList<RadioTrack>? Tracks = null,
    string? ArtworkPath = null)
{
    public IReadOnlyList<RadioTrack> TrackList => Tracks ?? Array.Empty<RadioTrack>();
}

