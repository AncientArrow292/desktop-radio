using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GtaRadio.Core;

namespace GtaRadio.Playback;

internal static partial class SpotifyApiPlayback
{
    internal const string RedirectUri = "http://127.0.0.1:48765/callback/";
    private const string Scope = "user-modify-playback-state user-read-playback-state";
    private const string PlayerUrl = "https://api.spotify.com/v1/me/player";
    private const int TracksPerBatch = 4;
    private static readonly TimeSpan DevicePollInterval = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan DesktopStartupTimeout = TimeSpan.FromSeconds(30);
    private static readonly HttpClient Http = new(new HttpClientHandler { MaxConnectionsPerServer = 8 })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private static readonly SemaphoreSlim TokenLock = new(1);
    private static readonly Random Random = new();
    private static readonly object RateLimitGate = new();
    private static DateTimeOffset _rateLimitUntil;
    private static ConcurrentDictionary<RadioTrack, SpotifyTrack> _trackMatches = new();

    public static async Task<(string DeviceId, bool IsLocalDesktop, SpotifyTrack[] Tracks, int PositionMs, long SampledAt)> PlayStationAsync(
        RadioStation station, string? previousTrackUri, SpotifyTrack[]? preparedTracks, int? resumePositionMs,
        (string Id, bool IsLocalDesktop)? previousDevice, Task readyToStart, CancellationToken cancellationToken,
        bool recoveringConnection = false, RadioTrack? startWith = null)
    {
        var tuneRequestedAt = Stopwatch.GetTimestamp();
        var preparation = PrepareTuneAsync(station, previousTrackUri, preparedTracks, startWith, cancellationToken);
        await Task.WhenAll(preparation, readyToStart).ConfigureAwait(false);
        var (accessToken, startedDesktop, preferredDevice, tracks) = await preparation.ConfigureAwait(false);
        var startPosition = resumePositionMs ?? ChooseStartPosition(tracks[0].DurationMs);
        if (startWith is not null)
        {
            if (tracks[0].CatalogTrack != startWith) startPosition = 0;
            else
            {
                var waitMs = (Stopwatch.GetTimestamp() - tuneRequestedAt) * 1000 / Stopwatch.Frequency;
                startPosition = (int)Math.Min(int.MaxValue, startPosition + waitMs);
            }
            var index = 0;
            while (index < tracks.Length - 1 && startPosition >= tracks[index].DurationMs)
            {
                startPosition -= tracks[index].DurationMs;
                index++;
            }
            if (index > 0) tracks = tracks.Skip(index).ToArray();
            startPosition = Math.Min(startPosition, tracks[0].DurationMs - 1);
        }
        var first = tracks[0];
        var body = CreatePlayRequest(tracks, startPosition);

        var (deviceId, isLocalDesktop) = await StartOnPlaybackDeviceAsync(
            accessToken, body, startedDesktop, preferredDevice, previousDevice, recoveringConnection, cancellationToken).ConfigureAwait(false);
        var (positionMs, sampledAt) = await VerifyStartPositionAsync(
            accessToken, deviceId, first.Uri, startPosition, cancellationToken).ConfigureAwait(false);
        if (isLocalDesktop)
        {
            SpotifyDesktopStartup.TryHideMinimizedWindow();
        }

        return (deviceId, isLocalDesktop, tracks, positionMs, sampledAt);
    }

    private static async Task<(string AccessToken, bool StartedDesktop, string? PreferredDevice, SpotifyTrack[] Tracks)> PrepareTuneAsync(
        RadioStation station, string? previousTrackUri, SpotifyTrack[]? preparedTracks, RadioTrack? startWith,
        CancellationToken cancellationToken)
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var preferredDevice = LoadSettings()?.DeviceId;
        var startedDesktop = preferredDevice is null && SpotifyDesktopStartup.TryStartIfClosed();
        var tracks = preparedTracks
            ?? await ResolveStationBatchAsync(accessToken, station, previousTrackUri, null, cancellationToken, startWith).ConfigureAwait(false);
        return (accessToken, startedDesktop, preferredDevice, tracks);
    }

    public static async Task<SpotifyTrack[]> PrepareNextBatchAsync(
        RadioStation station, SpotifyTrack? previousTrack, CancellationToken cancellationToken, RadioTrack? startWith = null)
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        return await ResolveStationBatchAsync(accessToken, station, previousTrack?.Uri, previousTrack?.CatalogTrack, cancellationToken, startWith)
            .ConfigureAwait(false);
    }

    public static async Task PlayNextBatchAsync(
        string deviceId, SpotifyTrack[] tracks, CancellationToken cancellationToken)
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        var body = CreatePlayRequest(tracks, 0);
        if (!await StartTrackAsync(accessToken, deviceId, body, cancellationToken).ConfigureAwait(false))
        {
            throw new SpotifyDeviceUnavailableException();
        }
    }

    public static async Task<(string? DeviceId, string? TrackUri, int? ProgressMs, bool IsPlaying)> GetPlaybackAsync(
        CancellationToken cancellationToken)
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        var state = await GetPlaybackStateAsync(accessToken, cancellationToken).ConfigureAwait(false);
        return (state?.Device?.Id, state?.Item?.Uri, state?.ProgressMs, state?.IsPlaying == true);
    }

    private static string CreatePlayRequest(SpotifyTrack[] tracks, int positionMs) =>
        Serialize(new SpotifyPlayRequest
        {
            Uris = tracks.Select(track => track.Uri).ToArray(),
            PositionMs = positionMs
        });

    private static int ChooseStartPosition(int durationMs)
    {
        if (durationMs <= 1)
        {
            return 0;
        }

        var inset = durationMs / 10;
        lock (Random)
        {
            return Random.Next(Math.Max(1, inset), durationMs - inset);
        }
    }

    private static async Task<SpotifyTrack[]> ResolveStationBatchAsync(
        string accessToken, RadioStation station, string? previousTrackUri, RadioTrack? after, CancellationToken cancellationToken,
        RadioTrack? startWith)
    {
        var candidates = OrderStationTracks(station.TrackList, after, startWith);

        var tracks = new List<SpotifyTrack>(TracksPerBatch);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        SpotifyTrack? repeat = null;
        var candidateIndex = 0;
        while (candidateIndex < candidates.Length && tracks.Count < TracksPerBatch && (tracks.Count == 0 || candidateIndex < 8))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(TracksPerBatch - tracks.Count, candidates.Length - candidateIndex);
            var matches = await Task.WhenAll(candidates.Skip(candidateIndex).Take(count)
                .Select(candidate => SearchTrackAsync(accessToken, candidate, cancellationToken))).ConfigureAwait(false);
            candidateIndex += count;
            foreach (var track in matches)
            {
                if (track is null || !seen.Add(track.Uri))
                {
                    continue;
                }
                if (startWith is null && track.Uri == previousTrackUri)
                {
                    repeat = track;
                }
                else
                {
                    tracks.Add(track);
                }
            }
        }

        if (tracks.Count > 0)
        {
            return tracks.ToArray();
        }
        if (repeat is not null)
        {
            return new[] { repeat };
        }

        throw new InvalidOperationException($"Spotify didn't find a playable match for {station.DisplayName}. Try tuning again.");
    }

    private static RadioTrack[] OrderStationTracks(IReadOnlyList<RadioTrack> tracks, RadioTrack? after, RadioTrack? startWith)
    {
        var catalog = tracks.Distinct().ToArray();
        if (catalog.Length == 0)
        {
            return catalog;
        }

        int start;
        if (startWith is not null)
        {
            start = Math.Max(0, Array.IndexOf(catalog, startWith));
        }
        else if (after is null)
        {
            lock (Random)
            {
                start = Random.Next(catalog.Length);
            }
        }
        else
        {
            start = (Array.IndexOf(catalog, after) + 1) % catalog.Length;
        }

        return catalog.Skip(start).Concat(catalog.Take(start)).ToArray();
    }

    private static async Task<bool> StartTrackAsync(string accessToken, string deviceId, string body, CancellationToken cancellationToken)
    {
        using var request = PlayerRequest(HttpMethod.Put, "/play", accessToken, deviceId);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        cancellationToken.ThrowIfCancellationRequested();
        // Once play is sent, the caller needs the result so it can pause this device if turned off.
        using var response = await SendPlayerRequestAsync(request).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        CheckApiResponse(response);
        return true;
    }

    private static async Task<(int PositionMs, long SampledAt)> VerifyStartPositionAsync(
        string accessToken, string deviceId, string uri, int positionMs, CancellationToken cancellationToken)
    {
        var position = (PositionMs: positionMs, SampledAt: Stopwatch.GetTimestamp());
        try
        {
            using var confirmation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            confirmation.CancelAfter(TimeSpan.FromSeconds(2));
            await Task.Delay(350, confirmation.Token).ConfigureAwait(false);
            var state = await GetPlaybackStateAsync(accessToken, confirmation.Token).ConfigureAwait(false);
            if (state is null || state.Device?.Id != deviceId || state.Item?.Uri != uri || !state.IsPlaying
                || state.ProgressMs is not int progress)
            {
                return position;
            }

            position = (progress, Stopwatch.GetTimestamp());
            if (progress >= positionMs - 1500)
            {
                return position;
            }

            confirmation.Token.ThrowIfCancellationRequested();
            var seekPosition = positionMs.ToString(CultureInfo.InvariantCulture);
            using var seek = PlayerRequest(HttpMethod.Put, $"/seek?position_ms={seekPosition}", accessToken, deviceId);
            // Finish a sent seek before the next tune can start a different track.
            using var seekResponse = await SendPlayerRequestAsync(seek).ConfigureAwait(false);
            if (seekResponse.IsSuccessStatusCode)
            {
                position = (positionMs, Stopwatch.GetTimestamp());
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or SerializationException or InvalidOperationException)
        {
            // Playback has already started. The caller still needs the device for the next pause.
        }

        return position;
    }

    private static async Task<SpotifyPlaybackState?> GetPlaybackStateAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var request = PlayerRequest(HttpMethod.Get, "", accessToken);
        using var response = await SendPlayerRequestAsync(request, cancellationToken).ConfigureAwait(false);
        CheckApiResponse(response);
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : Deserialize<SpotifyPlaybackState>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    public static async Task PauseAsync(string deviceId)
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        await PauseAsync(accessToken, deviceId).ConfigureAwait(false);
    }

    public static async Task PauseOwnedPlaybackAsync(string deviceId, IReadOnlyList<SpotifyTrack> queue)
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        var playback = await GetPlaybackStateAsync(accessToken, CancellationToken.None).ConfigureAwait(false);
        if (!OwnsPlayback(playback, deviceId, queue))
        {
            return;
        }

        await PauseAsync(accessToken, deviceId).ConfigureAwait(false);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            playback = await GetPlaybackStateAsync(accessToken, CancellationToken.None).ConfigureAwait(false);
            if (!OwnsPlayback(playback, deviceId, queue))
            {
                return;
            }
            await Task.Delay(250).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Spotify still reports active playback.");
    }

    private static bool OwnsPlayback(SpotifyPlaybackState? playback, string deviceId, IReadOnlyList<SpotifyTrack> queue) =>
        playback?.IsPlaying == true && playback.Device?.Id == deviceId
        && queue.Any(track => track.Uri == playback.Item?.Uri);

    private static async Task PauseAsync(string accessToken, string? deviceId)
    {
        using var request = PlayerRequest(HttpMethod.Put, "/pause", accessToken, deviceId);
        using var response = await SendPlayerRequestAsync(request).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        // A track can finish before the pause command reaches Spotify.
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var playback = await GetPlaybackStateAsync(accessToken, CancellationToken.None).ConfigureAwait(false);
            if (playback?.IsPlaying != true || (deviceId is not null && playback.Device?.Id != deviceId))
            {
                return;
            }
        }

        CheckApiResponse(response);
    }

    private static async Task<(string DeviceId, bool IsLocalDesktop)> StartOnPlaybackDeviceAsync(
        string accessToken, string body, bool startedDesktop, string? preferredDevice,
        (string Id, bool IsLocalDesktop)? previousDevice,
        bool recoveringConnection, CancellationToken cancellationToken)
    {
        if (preferredDevice is not null)
        {
            if (await StartTrackAsync(accessToken, preferredDevice, body, cancellationToken).ConfigureAwait(false))
            {
                return (preferredDevice, false);
            }
            throw new SpotifyDeviceUnavailableException();
        }

        if (!startedDesktop)
        {
            if (previousDevice is { IsLocalDesktop: true } knownDevice
                && await StartTrackAsync(accessToken, knownDevice.Id, body, cancellationToken).ConfigureAwait(false))
            {
                return knownDevice;
            }

            var current = await FindPlaybackDeviceAsync(accessToken, cancellationToken).ConfigureAwait(false);
            if (current?.Id is string deviceId && await StartTrackAsync(accessToken, deviceId, body, cancellationToken).ConfigureAwait(false))
            {
                return (deviceId, IsLocalDesktop(current));
            }
        }

        var desktop = await StartOnDesktopAsync(accessToken, body, startedDesktop, recoveringConnection, cancellationToken).ConfigureAwait(false);
        return (desktop.Id!, true);
    }

    private static async Task<SpotifyDevice> StartOnDesktopAsync(
        string accessToken, string body, bool startedDesktop, bool recoveringConnection, CancellationToken cancellationToken)
    {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(DesktopStartupTimeout);
        var launchesRemaining = startedDesktop ? 1 : 2;
        var windowHidden = false;
        var wakeAt = recoveringConnection && !startedDesktop ? DateTimeOffset.UtcNow.AddSeconds(5) : DateTimeOffset.MaxValue;
        try
        {
            if (startedDesktop)
            {
                await Task.Delay(DevicePollInterval, startup.Token).ConfigureAwait(false);
            }

            while (true)
            {
                startup.Token.ThrowIfCancellationRequested();
                if (SpotifyDesktopStartup.IsRunning())
                {
                    if (!windowHidden)
                    {
                        windowHidden = SpotifyDesktopStartup.TryHideMinimizedWindow();
                    }

                    var device = await FindPlaybackDeviceAsync(accessToken, startup.Token).ConfigureAwait(false);
                    if (device?.Id is string deviceId && await StartTrackAsync(accessToken, deviceId, body, startup.Token).ConfigureAwait(false))
                    {
                        return device;
                    }
                    if (device is null && DateTimeOffset.UtcNow >= wakeAt)
                    {
                        wakeAt = DateTimeOffset.MaxValue;
                        startup.Token.ThrowIfCancellationRequested();
                        try { SpotifyDesktopStartup.StartMinimized(); }
                        catch (InvalidOperationException) { /* Spotify may use a different install location. */ }
                    }
                }
                else if (launchesRemaining > 0)
                {
                    SpotifyDesktopStartup.StartMinimized();
                    launchesRemaining--;
                    windowHidden = false;
                    wakeAt = DateTimeOffset.MaxValue;
                }

                await Task.Delay(DevicePollInterval, startup.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SpotifyDeviceUnavailableException("Spotify did not become available. Check that the desktop client is signed in.");
        }
    }

    private static async Task<SpotifyDevice?> FindPlaybackDeviceAsync(string accessToken, CancellationToken cancellationToken)
    {
        var devices = await GetDevicesAsync(accessToken, cancellationToken).ConfigureAwait(false);
        return devices.FirstOrDefault(IsLocalDesktop);
    }

    internal static async Task<SpotifyDevice[]> GetDevicesAsync()
    {
        var accessToken = await GetAccessTokenAsync().ConfigureAwait(false);
        return await GetDevicesAsync(accessToken, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task<SpotifyDevice[]> GetDevicesAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var request = PlayerRequest(HttpMethod.Get, "/devices", accessToken);
        using var response = await SendPlayerRequestAsync(request, cancellationToken).ConfigureAwait(false);
        CheckApiResponse(response);
        var result = Deserialize<SpotifyDeviceList>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        return (result.Devices ?? new List<SpotifyDevice>())
            .Where(device => !device.IsRestricted && !string.IsNullOrWhiteSpace(device.Id))
            .ToArray();
    }

    private static bool IsLocalDesktop(SpotifyDevice device) =>
        string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase)
        && MatchesDesktopName(device.Name);

    private static HttpRequestMessage PlayerRequest(HttpMethod method, string path, string accessToken, string? deviceId = null)
    {
        var url = PlayerUrl + path;
        if (deviceId is not null)
        {
            url += (path.Contains("?") ? "&" : "?") + "device_id=" + Uri.EscapeDataString(deviceId);
        }

        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static async Task<HttpResponseMessage> SendPlayerRequestAsync(HttpRequestMessage request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (RateLimitGate)
        {
            var remaining = _rateLimitUntil - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                throw new SpotifyRateLimitException(remaining);
            }
        }

        var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode != 429)
        {
            return response;
        }

        using (response)
        {
            if (response.Content is { } content
                && IsQuotaExceeded(await content.ReadAsStringAsync().ConfigureAwait(false)))
                throw new SpotifyQuotaExceededException();

            var now = DateTimeOffset.UtcNow;
            var retry = response.Headers.RetryAfter;
            var retryAt = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromSeconds(15));
            lock (RateLimitGate)
            {
                if (retryAt > _rateLimitUntil)
                {
                    _rateLimitUntil = retryAt;
                }
                throw new SpotifyRateLimitException(_rateLimitUntil - now);
            }
        }
    }

    private static bool IsQuotaExceeded(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        try { return Deserialize<SpotifyErrorResponse>(body)?.Error?.Reason == "QUOTA_EXCEEDED"; }
        catch (SerializationException) { return false; }
    }

    [DataContract]
    private sealed class SpotifyErrorResponse
    {
        [DataMember(Name = "error")] public SpotifyError? Error { get; set; }
    }

    [DataContract]
    private sealed class SpotifyError
    {
        [DataMember(Name = "reason")] public string? Reason { get; set; }
    }

    private static void CheckApiResponse(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        CheckServiceAvailability(response);
        throw new InvalidOperationException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Reconnect Spotify from the tray.",
            HttpStatusCode.Forbidden => "Check Spotify Premium and the developer app's user access.",
            HttpStatusCode.NotFound => "Activate a Spotify device and try again.",
            _ => $"Spotify returned HTTP {(int)response.StatusCode}."
        });
    }

    private static void CheckServiceAvailability(HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
            return;

        var retry = response.Headers.RetryAfter;
        var delay = retry?.Date is { } retryAt
            ? retryAt - DateTimeOffset.UtcNow
            : retry?.Delta ?? TimeSpan.Zero;
        throw new SpotifyServiceUnavailableException((int)response.StatusCode, delay);
    }

    private static async Task<string> GetAccessTokenAsync()
    {
        await TokenLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var settings = LoadSettings();
            var token = LoadToken();
            if (settings is null || token is null || string.IsNullOrWhiteSpace(token.AccessToken)
                || (token.ClientId is not null && !string.Equals(token.ClientId, settings.ClientId, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("Open Spotify settings from the radio menu and connect your account.");
            }

            if (token.ExpiresAtUnix <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60)
            {
                token = await RefreshTokenAsync(settings, token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Reconnect Spotify from the tray.");
            }

            return token.AccessToken;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    internal static string? SavedClientId => LoadSettings()?.ClientId;
    internal static bool HasConnection => LoadToken() is { AccessToken.Length: > 0 } token
        && LoadSettings() is { } settings
        && (token.ClientId is null || string.Equals(token.ClientId, settings.ClientId, StringComparison.Ordinal));
    internal static string? PreferredDeviceId => LoadSettings()?.DeviceId;
    internal static string PreferredDeviceName => LoadSettings()?.DeviceName ?? "This computer";

    internal static async Task ConnectClientAsync(string clientId, CancellationToken cancellationToken = default)
    {
        var settings = new SpotifySettings(clientId);
        var token = await AuthorizeAsync(settings, cancellationToken).ConfigureAwait(false);
        await TokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WriteSettings(settings.ClientId, null);
            SaveToken(token);
            _trackMatches = new();
        }
        finally
        {
            TokenLock.Release();
        }
    }

    internal static async Task SetDeviceAsync(SpotifyDevice? device)
    {
        await TokenLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var settings = LoadSettings() ?? throw new InvalidOperationException("Connect your Spotify account first.");
            WriteSettings(settings.ClientId, device);
        }
        finally
        {
            TokenLock.Release();
        }
    }

    internal static async Task DisconnectAsync()
    {
        await TokenLock.WaitAsync().ConfigureAwait(false);
        try
        {
            File.Delete(TokenPath);
            File.Delete(SettingsPath);
            _trackMatches = new();
            lock (RateLimitGate) { _rateLimitUntil = default; }
        }
        finally
        {
            TokenLock.Release();
        }
    }

    private static void WriteSettings(string clientId, SpotifyDevice? device)
    {
        Directory.CreateDirectory(SettingsDirectory);
        File.WriteAllText(SettingsPath, Serialize(new SpotifyConfig
        {
            ClientId = clientId, DeviceId = device?.Id, DeviceName = device?.Name,
        }));
    }

    private static partial string GetSettingsDirectory();
    private static partial string GetDisplayName();
    private static partial bool MatchesDesktopName(string? deviceName);

    private static async Task<SpotifyTrack?> SearchTrackAsync(string accessToken, RadioTrack track, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var matches = _trackMatches;
        if (matches.TryGetValue(track, out var existing))
        {
            return existing;
        }

        var primaryArtist = Regex.Split(track.Artist.Trim(), @"\s+(?:feat\.?|ft\.?|featuring)\s+|,\s+", RegexOptions.IgnoreCase)[0];
        var query = $"{track.Title} {primaryArtist}".Trim();
        var url = "https://api.spotify.com/v1/search?q=" + Uri.EscapeDataString(query) + "&type=track&limit=5";

        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await SendPlayerRequestAsync(request, cancellationToken).ConfigureAwait(false);
        CheckApiResponse(response);

        var root = Deserialize<SpotifySearchResponse>(await response.Content.ReadAsStringAsync().ConfigureAwait(true));
        var artistKey = NormalizeSearchName(primaryArtist);
        var titleKey = NormalizeSearchTitle(track.Title);
        var item = root.Tracks?.Items?.FirstOrDefault(candidate =>
            !string.IsNullOrWhiteSpace(candidate.Uri)
            && candidate.DurationMs > 0
            && candidate.IsPlayable != false
            && titleKey == NormalizeSearchTitle(candidate.Name ?? string.Empty)
            && (artistKey.Length == 0 || candidate.Artists?.Any(artist =>
                NormalizeSearchName(artist.Name ?? string.Empty) == artistKey) == true));
        if (item is null)
        {
            return null;
        }

        var artists = string.Join(", ", item.Artists?.Select(artist => artist.Name) ?? Enumerable.Empty<string?>());
        var match = new SpotifyTrack(item.Uri, item.DurationMs,
            new RadioTrack(string.IsNullOrWhiteSpace(artists) ? track.Artist : artists, item.Name ?? track.Title), track);
        matches.TryAdd(track, match);
        return match;
    }

    private static string NormalizeSearchTitle(string title)
    {
        var withoutRemaster = Regex.Replace(title,
            @"\s+(?:-\s*|\()(?:\d{4}\s+)?remaster(?:ed)?(?:\s+\d{4})?\)?$", string.Empty, RegexOptions.IgnoreCase);
        return NormalizeSearchName(withoutRemaster);
    }

    private static string NormalizeSearchName(string value)
    {
        return new string(value.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c))
            .Select(char.ToLowerInvariant).ToArray());
    }

    private static async Task<SpotifyToken> AuthorizeAsync(SpotifySettings settings, CancellationToken cancellationToken)
    {
        using var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add(RedirectUri);
            listener.Start();
        }
        catch (HttpListenerException)
        {
            throw new InvalidOperationException("The local Spotify sign-in listener could not start on port 48765.");
        }

        var verifier = CreateRandomString(64);
        var challenge = CreateCodeChallenge(verifier);
        var state = CreateRandomString(32);
        var authorizationUrl = "https://accounts.spotify.com/authorize?" + string.Join("&", new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = Scope,
            ["state"] = state,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = challenge
        }.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

        cancellationToken.ThrowIfCancellationRequested();
        Process.Start(new ProcessStartInfo { FileName = authorizationUrl, UseShellExecute = true });
        var code = await WaitForAuthorizationCodeAsync(listener, state, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return await ExchangeCodeAsync(settings, code, verifier);
    }

    private static async Task<string> WaitForAuthorizationCodeAsync(HttpListener listener, string state, CancellationToken cancellationToken)
    {
        var deadline = Task.Delay(TimeSpan.FromMinutes(3), cancellationToken);
        while (true)
        {
            var contextTask = listener.GetContextAsync();
            if (await Task.WhenAny(contextTask, deadline).ConfigureAwait(false) != contextTask)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Spotify sign-in timed out. Start it again from the tray.");
            }

            var context = await contextTask.ConfigureAwait(false);
            var query = context.Request.QueryString;
            if (context.Request.HttpMethod != "GET" || !string.Equals(query["state"], state, StringComparison.Ordinal))
            {
                RespondToBrowser(context.Response, 400, $"Start sign-in from Spotify settings in {GetDisplayName()}.");
                continue;
            }

            var code = query["code"];
            if (!string.IsNullOrEmpty(query["error"]) || string.IsNullOrWhiteSpace(code))
            {
                RespondToBrowser(context.Response, 400, $"Spotify did not grant access. Return to {GetDisplayName()}.");
                throw new InvalidOperationException("Spotify authorization was declined or incomplete.");
            }

            RespondToBrowser(context.Response, 200, $"Sign-in response received. Return to {GetDisplayName()} to finish.");
            return code!;
        }
    }

    private static void RespondToBrowser(HttpListenerResponse response, int status, string message)
    {
        using (response)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            response.StatusCode = status;
            response.ContentType = "text/plain; charset=utf-8";
            response.Headers["Cache-Control"] = "no-store";
            response.ContentLength64 = bytes.Length;
            try
            {
                response.OutputStream.Write(bytes, 0, bytes.Length);
            }
            catch (HttpListenerException)
            {
                // The browser can close the tab before receiving the confirmation.
            }
        }
    }

    private static async Task<SpotifyToken> ExchangeCodeAsync(SpotifySettings settings, string code, string verifier)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = verifier
        });
        using var response = await Http.PostAsync("https://accounts.spotify.com/api/token", content).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            CheckServiceAvailability(response);
            throw new InvalidOperationException("Spotify could not finish sign-in. Check the Client ID and exact redirect URI in your Spotify app settings.");
        }

        return ParseToken(await response.Content.ReadAsStringAsync().ConfigureAwait(false), settings.ClientId);
    }

    private static async Task<SpotifyToken?> RefreshTokenAsync(SpotifySettings settings, SpotifyToken token)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = token.RefreshToken
        });
        using var response = await Http.PostAsync("https://accounts.spotify.com/api/token", content).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            CheckServiceAvailability(response);
            return null;
        }

        var refreshed = ParseToken(await response.Content.ReadAsStringAsync().ConfigureAwait(false), settings.ClientId);
        if (string.IsNullOrWhiteSpace(refreshed.RefreshToken))
        {
            refreshed.RefreshToken = token.RefreshToken;
        }

        return SaveToken(refreshed);
    }

    private static SpotifyToken ParseToken(string json, string clientId)
    {
        var values = Deserialize<SpotifyTokenResponse>(json);
        return new SpotifyToken
        {
            ClientId = clientId,
            AccessToken = values.AccessToken ?? string.Empty,
            RefreshToken = values.RefreshToken ?? string.Empty,
            ExpiresAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (values.ExpiresIn > 0 ? values.ExpiresIn : 3_600)
        };
    }

    private static SpotifySettings? LoadSettings()
    {
        return ReadSettings(SettingsPath)
            ?? ReadSettings(Path.Combine(AppContext.BaseDirectory, "spotify.json"));
    }

    private static SpotifySettings? ReadSettings(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var values = Deserialize<SpotifyConfig>(File.ReadAllText(path));
            if (values is null || string.IsNullOrWhiteSpace(values.ClientId))
            {
                return null;
            }

            var clientId = values.ClientId!;
            return new SpotifySettings(clientId.Trim(), values.DeviceId, values.DeviceName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static SpotifyToken? LoadToken()
    {
        var path = TokenPath;
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return Deserialize<SpotifyToken>(File.ReadAllText(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static SpotifyToken SaveToken(SpotifyToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenPath)!);
        File.WriteAllText(TokenPath, Serialize(token));
        return token;
    }

    private static string CreateRandomString(int length)
    {
        var bytes = new byte[length];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Base64Url(bytes);
    }

    private static string CreateCodeChallenge(string verifier)
    {
        using var sha = SHA256.Create();
        return Base64Url(sha.ComputeHash(Encoding.UTF8.GetBytes(verifier)));
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string SettingsDirectory => GetSettingsDirectory();
    internal static string LocalDataDirectory => SettingsDirectory;

    private static string SettingsPath => Path.Combine(SettingsDirectory, "spotify.json");
    private static string TokenPath => Path.Combine(SettingsDirectory, "spotify-token.json");

    private static T Deserialize<T>(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream)!;
    }

    private static string Serialize<T>(T value)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class SpotifySettings
    {
        public SpotifySettings(string clientId, string? deviceId = null, string? deviceName = null)
        {
            ClientId = clientId;
            DeviceId = deviceId;
            DeviceName = deviceName;
        }
        public string ClientId { get; }
        public string? DeviceId { get; }
        public string? DeviceName { get; }
    }

    internal sealed class SpotifyTrack
    {
        public SpotifyTrack(string uri, int durationMs, RadioTrack track, RadioTrack catalogTrack)
        {
            Uri = uri;
            DurationMs = durationMs;
            Track = track;
            CatalogTrack = catalogTrack;
        }

        public string Uri { get; }
        public int DurationMs { get; }
        public RadioTrack Track { get; }
        public RadioTrack CatalogTrack { get; }
    }

    [DataContract]
    private sealed class SpotifyConfig
    {
        [DataMember(Name = "client_id")]
        public string? ClientId { get; set; }

        [DataMember(Name = "device_id", EmitDefaultValue = false)]
        public string? DeviceId { get; set; }

        [DataMember(Name = "device_name", EmitDefaultValue = false)]
        public string? DeviceName { get; set; }
    }

    [DataContract]
    private sealed class SpotifyDeviceList
    {
        [DataMember(Name = "devices")]
        public List<SpotifyDevice>? Devices { get; set; }
    }

    [DataContract]
    private sealed class SpotifyPlaybackState
    {
        [DataMember(Name = "device")]
        public SpotifyDevice? Device { get; set; }

        [DataMember(Name = "item")]
        public SpotifySearchTrack? Item { get; set; }

        [DataMember(Name = "is_playing")]
        public bool IsPlaying { get; set; }

        [DataMember(Name = "progress_ms")]
        public int? ProgressMs { get; set; }
    }

    [DataContract]
    internal sealed class SpotifyDevice
    {
        [DataMember(Name = "id")]
        public string? Id { get; set; }

        [DataMember(Name = "name")]
        public string? Name { get; set; }

        [DataMember(Name = "type")]
        public string? Type { get; set; }

        [DataMember(Name = "is_active")]
        public bool IsActive { get; set; }

        [DataMember(Name = "is_restricted")]
        public bool IsRestricted { get; set; }

        public override string ToString() => Id is null ? "This computer" : $"{Name ?? "Spotify device"} ({Type ?? "device"})";
    }

    [DataContract]
    private sealed class SpotifySearchResponse
    {
        [DataMember(Name = "tracks")]
        public SpotifyTrackPage? Tracks { get; set; }
    }

    [DataContract]
    private sealed class SpotifyTrackPage
    {
        [DataMember(Name = "items")]
        public List<SpotifySearchTrack>? Items { get; set; }
    }

    [DataContract]
    private sealed class SpotifySearchTrack
    {
        [DataMember(Name = "name")]
        public string? Name { get; set; }

        [DataMember(Name = "artists")]
        public List<SpotifyArtist>? Artists { get; set; }

        [DataMember(Name = "is_playable")]
        public bool? IsPlayable { get; set; }

        [DataMember(Name = "uri")]
        public string Uri { get; set; } = string.Empty;

        [DataMember(Name = "duration_ms")]
        public int DurationMs { get; set; }
    }

    [DataContract]
    private sealed class SpotifyArtist
    {
        [DataMember(Name = "name")]
        public string? Name { get; set; }
    }

    [DataContract]
    private sealed class SpotifyPlayRequest
    {
        [DataMember(Name = "uris")]
        public string[] Uris { get; set; } = Array.Empty<string>();

        [DataMember(Name = "position_ms")]
        public int PositionMs { get; set; }
    }

    [DataContract]
    private sealed class SpotifyTokenResponse
    {
        [DataMember(Name = "access_token")]
        public string? AccessToken { get; set; }

        [DataMember(Name = "refresh_token")]
        public string? RefreshToken { get; set; }

        [DataMember(Name = "expires_in")]
        public long ExpiresIn { get; set; }
    }

    [DataContract]
    private sealed class SpotifyToken
    {
        [DataMember(Name = "ClientId")]
        public string? ClientId { get; set; }

        [DataMember(Name = "AccessToken")]
        public string AccessToken { get; set; } = string.Empty;

        [DataMember(Name = "RefreshToken")]
        public string RefreshToken { get; set; } = string.Empty;

        [DataMember(Name = "ExpiresAtUnix")]
        public long ExpiresAtUnix { get; set; }
    }
}

internal sealed class SpotifyDeviceUnavailableException : InvalidOperationException
{
    public SpotifyDeviceUnavailableException(
        string message = "The selected Spotify device is unavailable. Open Spotify on that device or choose another in Spotify settings.")
        : base(message)
    {
    }
}
