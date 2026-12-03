using SpotifyTrack = GtaRadio.Playback.SpotifyApiPlayback.SpotifyTrack;

namespace GtaRadio.Playback;

internal sealed class SpotifyQueueBoundary
{
    public const int DefaultPollMs = 5000;
    private DateTimeOffset? _expectedEnd;

    public void StartBatch(SpotifyTrack[] tracks, int positionMs, DateTimeOffset now)
    {
        _expectedEnd = now.AddMilliseconds(Math.Max(0, tracks.Sum(track => (long)track.DurationMs) - positionMs));
    }

    public bool ReachedEnd(SpotifyTrack? current, SpotifyTrack last, int? progress, bool isPlaying, DateTimeOffset now)
    {
        if (_expectedEnd is not { } end || now < end.AddMilliseconds(-350))
        {
            return false;
        }

        return current is null || (current == last
            && (progress is < 3000 || (!isPlaying && (progress is null || last.DurationMs - progress <= 2500))));
    }

    public int Observe(SpotifyTrack? current, SpotifyTrack[] tracks, int? progress, bool isPlaying, DateTimeOffset now)
    {
        if (current is not null && progress is int position)
        {
            if (isPlaying)
            {
                var remaining = Math.Max(0, current.DurationMs - position);
                var index = Array.IndexOf(tracks, current);
                _expectedEnd = now.AddMilliseconds(remaining + tracks.Skip(index + 1).Sum(track => (long)track.DurationMs));
                return Math.Min(DefaultPollMs, Math.Max(500, remaining + 250));
            }

            if (current.DurationMs - position > 2500
                && (position >= 3000 || (_expectedEnd is { } end && now < end.AddMilliseconds(-350))))
            {
                _expectedEnd = null;
            }
        }

        return InitialPollMs(now);
    }

    public int InitialPollMs(DateTimeOffset now) =>
        _expectedEnd is { } end
            ? (int)Math.Min(DefaultPollMs, Math.Max(500, (end - now).TotalMilliseconds + 250))
            : DefaultPollMs;
}
