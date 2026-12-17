namespace GtaRadio.Core;

public sealed class RadioBroadcastClock
{
    private const int EstimatedTrackDurationMs = 210_000;
    private readonly Dictionary<RadioTrack, int> _durations = new();
    private readonly Dictionary<string, BroadcastAnchor> _anchors = new(StringComparer.Ordinal);

    public void LearnDuration(RadioTrack track, int durationMs)
    {
        if (durationMs > 0) _durations[track] = durationMs;
    }

    public void Observe(RadioStation station, RadioTrack track, int positionMs, DateTimeOffset now)
    {
        _anchors[station.Id] = new BroadcastAnchor(track, positionMs, now);
    }

    public (RadioTrack Track, int PositionMs) GetCurrent(RadioStation station, DateTimeOffset now)
    {
        var tracks = station.TrackList.Distinct().ToArray();
        if (tracks.Length == 0) throw new InvalidOperationException("This station has no scheduled tracks.");

        var durations = tracks.Select(track => _durations.TryGetValue(track, out var duration)
            ? duration : EstimatedTrackDurationMs).ToArray();
        var cycleMs = durations.Sum(duration => (long)duration);
        var index = 0;
        var elapsed = now.ToUnixTimeMilliseconds() + StationOffset(station.Id);
        if (_anchors.TryGetValue(station.Id, out var anchor))
        {
            var anchorIndex = Array.IndexOf(tracks, anchor.Track);
            if (anchorIndex >= 0)
            {
                index = anchorIndex;
                elapsed = anchor.PositionMs + Math.Max(0, (long)(now - anchor.At).TotalMilliseconds);
            }
        }

        var offset = ((elapsed % cycleMs) + cycleMs) % cycleMs;
        while (offset >= durations[index])
        {
            offset -= durations[index];
            index = (index + 1) % tracks.Length;
        }
        return (tracks[index], (int)offset);
    }

    private static long StationOffset(string id)
    {
        uint hash = 2166136261;
        foreach (var character in id) hash = unchecked((hash ^ character) * 16777619);
        return hash;
    }

    private sealed record BroadcastAnchor(RadioTrack Track, int PositionMs, DateTimeOffset At);
}
