namespace GtaRadio.Playback;

internal sealed class SpotifyServiceUnavailableException : InvalidOperationException
{
    private readonly TimeSpan _retryAfter;

    public SpotifyServiceUnavailableException(int statusCode, TimeSpan retryAfter)
        : base($"Spotify is temporarily unavailable (HTTP {statusCode}).")
    {
        _retryAfter = retryAfter;
    }

    public int RetryDelayMs(int previousRetries)
    {
        var backoffMs = 2000 << Math.Min(previousRetries, 3);
        return (int)Math.Min(int.MaxValue, Math.Max(backoffMs, _retryAfter.TotalMilliseconds));
    }
}
