using System.IO;
using System.Windows.Media;
using GtaRadio.Core;

namespace GtaRadio.Windows;

internal sealed class LocalSpokenPlayback : IDisposable
{
    internal const string PodcastShelf = "podcasts";
    private readonly MediaPlayer _player = new();
    private readonly RadioBroadcastClock _clock = new();
    private RadioStation? _talk;
    private RadioTrack? _segment;
    private string? _path;
    private int _seekMs;
    private bool _paused;

    internal LocalSpokenPlayback()
    {
        _player.MediaOpened += (_, _) => OnOpened();
        _player.MediaEnded += (_, _) => OnEnded();
        _player.MediaFailed += (_, _) =>
        {
            if (_path is not null) Finish("Windows could not play this recording.");
        };
    }

    internal event Action<RadioTrack?, string>? StatusChanged;

    internal void SetVolume(int volume, RadioListeningMode mode)
    {
        var level = mode switch
        {
            RadioListeningMode.Venue => .55,
            RadioListeningMode.Room => .80,
            RadioListeningMode.Vehicle or RadioListeningMode.Parked => .90,
            _ => 1.0
        };
        _player.Volume = volume / 100.0 * level;
    }

    internal void TuneTalk(RadioStation station, IReadOnlyList<string> recordings)
    {
        Stop();
        var tracks = recordings.Where(File.Exists)
            .Select(path => new RadioTrack(path, Path.GetFileNameWithoutExtension(path))).ToArray();
        if (tracks.Length == 0)
        {
            StatusChanged?.Invoke(null, "Add recordings for this station in Spoken radio and podcasts.");
            return;
        }

        _talk = station with { Tracks = tracks };
        TuneTalkPosition();
    }

    internal void PlayEpisode(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException("The recording is missing from this computer.");
        if (_talk is null && _path == path)
        {
            _player.Play();
            _paused = false;
            StatusChanged?.Invoke(new RadioTrack("", Path.GetFileNameWithoutExtension(path)), "Podcast");
            return;
        }

        Stop();
        Open(path, 0);
    }

    internal void PauseEpisode()
    {
        if (_talk is not null || _path is null || _paused) return;
        _player.Pause();
        _paused = true;
        StatusChanged?.Invoke(new RadioTrack("", Path.GetFileNameWithoutExtension(_path)), "Podcast paused");
    }

    internal void Stop()
    {
        _path = null;
        _talk = null;
        _segment = null;
        _paused = false;
        _player.Close();
    }

    private void TuneTalkPosition()
    {
        if (_talk is not { } station) return;
        var (track, positionMs) = _clock.GetCurrent(station, DateTimeOffset.UtcNow);
        _segment = track;
        Open(track.Artist, positionMs);
    }

    private void Open(string path, int seekMs)
    {
        _path = path;
        _seekMs = seekMs;
        _player.Open(new Uri(path, UriKind.Absolute));
    }

    private void OnOpened()
    {
        if (_path is not { } path) return;
        if (_player.NaturalDuration.HasTimeSpan)
        {
            var length = (int)Math.Min(int.MaxValue, _player.NaturalDuration.TimeSpan.TotalMilliseconds);
            if (_talk is { } station && _segment is { } segment)
            {
                _clock.LearnDuration(segment, length);
                var (airing, offset) = _clock.GetCurrent(station, DateTimeOffset.UtcNow);
                if (airing != segment)
                {
                    _segment = airing;
                    Open(airing.Artist, offset);
                    return;
                }
                _seekMs = offset;
                _clock.Observe(station, segment, _seekMs, DateTimeOffset.UtcNow);
            }
            _player.Position = TimeSpan.FromMilliseconds(Math.Min(_seekMs, Math.Max(0, length - 1)));
        }
        if (!_paused) _player.Play();
        StatusChanged?.Invoke(new RadioTrack("", Path.GetFileNameWithoutExtension(path)),
            _talk is not null ? "Spoken radio" : _paused ? "Podcast paused" : "Podcast");
    }

    private void OnEnded()
    {
        if (_path is null) return;
        if (_talk is not { } station || _segment is null)
        {
            Finish("Podcast ended");
            return;
        }
        var tracks = station.TrackList;
        var index = Array.IndexOf(tracks.ToArray(), _segment);
        var next = tracks[(index + 1) % tracks.Count];
        _clock.Observe(station, next, 0, DateTimeOffset.UtcNow);
        _segment = next;
        if (File.Exists(next.Artist)) Open(next.Artist, 0);
        else Finish("A spoken radio recording is missing.");
    }

    private void Finish(string status)
    {
        Stop();
        StatusChanged?.Invoke(null, status);
    }

    public void Dispose() => Stop();
}
