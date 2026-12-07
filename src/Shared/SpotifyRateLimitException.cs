namespace GtaRadio.Playback;

internal sealed class SpotifyQuotaExceededException : InvalidOperationException
{
    public SpotifyQuotaExceededException()
        : base("Your Spotify Developer account has reached its API quota. Try again later from Spotify settings.") { }
}

internal sealed class SpotifyRateLimitException : InvalidOperationException
{
    public SpotifyRateLimitException(TimeSpan wait)
        : base($"Spotify is limiting requests. Retry available at {(DateTimeOffset.Now + wait):h:mm tt}.")
    {
        RetryDelayMs = (int)Math.Min(int.MaxValue, Math.Max(1000, wait.TotalMilliseconds));
    }

    public int RetryDelayMs { get; }
}
