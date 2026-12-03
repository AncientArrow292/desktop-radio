namespace GtaRadio.Playback;

internal sealed class SpotifyRateLimitException : InvalidOperationException
{
    public SpotifyRateLimitException(TimeSpan wait)
        : base($"Spotify is limiting requests. Try again in about {Math.Max(1, Math.Ceiling(wait.TotalMinutes)):0} min.")
    {
        RetryDelayMs = (int)Math.Min(int.MaxValue, Math.Max(1000, wait.TotalMilliseconds));
    }

    public int RetryDelayMs { get; }
}
