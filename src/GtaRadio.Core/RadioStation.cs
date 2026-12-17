namespace GtaRadio.Core;

public enum RadioStationKind
{
    Music,
    Talk
}

public enum RadioListeningMode
{
    Vehicle,
    Parked,
    Portable,
    Room,
    Venue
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

