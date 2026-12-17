using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace GtaRadio.Core;

public sealed class RadioLibrary
{
    public const int PresetCount = 6;
    public const int FileLimit = 8 * 1024 * 1024;
    private const int StationLimit = 48;
    private const int TrackLimit = 150;
    private const int HistoryLimit = 30;
    private readonly string _path;
    private LibraryFile _data;

    public RadioLibrary(string directory)
    {
        _path = Path.Combine(directory, "radio-library.json");
        try
        {
            _data = File.Exists(_path) ? Read<LibraryFile>(File.ReadAllText(_path)) : new LibraryFile();
            _data.Stations ??= new();
            _data.History ??= new();
            _data.Presets ??= new();
        }
        catch (Exception ex) when (ex is IOException or SerializationException or UnauthorizedAccessException)
        {
            _data = new();
        }
    }

    public static IReadOnlyList<string> ShortcutKeys { get; } = Enumerable.Range(0, 10).Select(i => $"D{i}")
        .Concat(Enumerable.Range(1, 12).Select(i => $"F{i}")).ToArray();
    public bool HistoryEnabled => _data.HistoryEnabled;
    public bool MusicMuted => _data.MusicMuted;
    public bool ControllerEnabled => _data.ControllerEnabled;
    public int LocalVolume => Math.Max(0, Math.Min(100, _data.LocalVolume ?? 80));
    public RadioListeningMode ListeningMode => _data.ListeningMode;
    public IReadOnlyList<string> Discoveries => _data.Discoveries ?? new List<string>();
    public IReadOnlyList<string> LocalRecordings(string channel) =>
        _data.Recordings?.FirstOrDefault(entry => entry.Channel == channel)?.Files ?? new List<string>();
    public IReadOnlyList<HeardTrack> History => _data.History!;
    public IReadOnlyList<RadioPreset> Presets => _data.Presets!;
    public IReadOnlyList<RadioStation> WithCustomStations(IReadOnlyList<RadioStation> stations) =>
        stations.Concat(_data.Stations!.Select((station, index) => new RadioStation(station.Id!, station.Name!,
            stations.Count + index + 1, Tracks: station.Tracks!.Select(track => new RadioTrack(track.Artist!, track.Title!)).ToArray()))).ToArray();

    public bool MarkSetupSeen()
    {
        if (_data.SeenSetup) return false;
        _data.SeenSetup = true;
        Save();
        return true;
    }

    public void SetListeningOptions(RadioListeningMode mode, bool musicMuted, bool controllerEnabled, int localVolume)
    {
        var previous = (_data.ListeningMode, _data.MusicMuted, _data.ControllerEnabled, _data.LocalVolume);
        (_data.ListeningMode, _data.MusicMuted, _data.ControllerEnabled, _data.LocalVolume) =
            (mode, musicMuted, controllerEnabled, Math.Max(0, Math.Min(100, localVolume)));
        try { Save(); }
        catch
        {
            (_data.ListeningMode, _data.MusicMuted, _data.ControllerEnabled, _data.LocalVolume) = previous;
            throw;
        }
    }

    public void DiscoverStation(string id)
    {
        if (Discoveries.Contains(id)) return;
        var previous = _data.Discoveries;
        _data.Discoveries = Discoveries.Append(id).ToList();
        try { Save(); }
        catch { _data.Discoveries = previous; throw; }
    }

    public void SetLocalRecordings(string channel, IEnumerable<string> files)
    {
        var next = files.Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(150).ToList();
        var previous = _data.Recordings;
        _data.Recordings = (previous ?? new List<RecordingCollection>()).Where(entry => entry.Channel != channel).ToList();
        if (next.Count > 0) _data.Recordings.Add(new RecordingCollection { Channel = channel, Files = next });
        try { Save(); }
        catch { _data.Recordings = previous; throw; }
    }

    public void SetPreset(int slot, string? stationId, string key)
    {
        if (slot < 1 || slot > PresetCount || !ShortcutKeys.Contains(key))
            throw new InvalidOperationException("Choose a valid preset and shortcut.");
        if (stationId is not null && Presets.Any(preset => preset.Slot != slot && preset.Key == key))
            throw new InvalidOperationException("That shortcut is already assigned.");
        _data.Presets!.RemoveAll(preset => preset.Slot == slot);
        if (stationId is not null) _data.Presets.Add(new RadioPreset { Slot = slot, StationId = stationId, Key = key });
        Save();
    }

    public void AddStation(string name, string songLines)
    {
        var tracks = new List<TrackFile>();
        foreach (var line in songLines.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split(new[] { " - ", " — ", "\t" }, 2, StringSplitOptions.None);
            if (fields.Length != 2) throw new InvalidOperationException("Enter one song per line as Artist - Song.");
            tracks.Add(new TrackFile { Artist = fields[0], Title = fields[1] });
        }
        AddValidated(new[] { Validate(new StationFile { Name = name, Tracks = tracks }) });
    }

    public int ImportStations(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > FileLimit)
            throw new InvalidOperationException("The station file exceeds 8 MB.");
        StationShare share;
        try { share = Read<StationShare>(json); }
        catch (SerializationException)
        {
            throw new InvalidOperationException("This file is not a valid Desktop Radio station export.");
        }
        if (share.Version != 1 || share.Stations is not { Count: > 0 })
            throw new InvalidOperationException("Choose a version 1 Desktop Radio station export.");
        var stations = share.Stations.Select(Validate).ToArray();
        AddValidated(stations);
        return stations.Length;
    }

    public string ExportStations() => Write(new StationShare
    {
        Version = 1,
        Stations = _data.Stations!.Select(station => new StationFile
        {
            Name = station.Name, Tracks = station.Tracks,
        }).ToList(),
    });

    public void SetHistoryEnabled(bool enabled)
    {
        if (HistoryEnabled == enabled && (enabled || History.Count == 0)) return;
        var previousHistory = _data.History!;
        var previousSetting = HistoryEnabled;
        _data.HistoryEnabled = enabled;
        if (!enabled) _data.History = new();
        try { Save(); }
        catch
        {
            _data.HistoryEnabled = previousSetting;
            _data.History = previousHistory;
            throw;
        }
    }

    public void RememberTrack(string uri, RadioTrack track)
    {
        if (!HistoryEnabled || SpotifyUrl(uri) is null || History.FirstOrDefault()?.Uri == uri) return;
        _data.History!.Insert(0, new HeardTrack { Uri = uri, Title = track.Title, Artist = track.Artist });
        if (History.Count > HistoryLimit) _data.History.RemoveAt(HistoryLimit);
        Save();
    }

    public static string? SpotifyUrl(string? uri) =>
        uri is not null && Regex.IsMatch(uri, @"\Aspotify:track:[A-Za-z0-9]{22}\z")
            ? "https://open.spotify.com/track/" + uri.Substring("spotify:track:".Length) : null;

    public static string ReadStationFile(Stream input)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (output.Length + count > FileLimit) throw new InvalidOperationException("The station file exceeds 8 MB.");
            output.Write(buffer, 0, count);
        }
        return Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF');
    }

    private void AddValidated(IReadOnlyList<StationFile> stations)
    {
        if (_data.Stations!.Count + stations.Count > StationLimit)
            throw new InvalidOperationException($"The library supports up to {StationLimit} custom stations.");
        _data.Stations.AddRange(stations);
        Save();
    }

    private static StationFile Validate(StationFile? station)
    {
        if (station?.Tracks is not { Count: > 0 and <= TrackLimit })
            throw new InvalidOperationException($"Each station needs 1–{TrackLimit} songs.");
        return new StationFile
        {
            Id = "custom-" + Guid.NewGuid().ToString("N"),
            Name = ValidText(station.Name, 64),
            Tracks = station.Tracks.Select(track => new TrackFile
            {
                Title = ValidText(track?.Title, 160), Artist = ValidText(track?.Artist, 160),
            }).ToList(),
        };
    }

    private static string ValidText(string? text, int max)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value!.Length > max || value.Any(char.IsControl))
            throw new InvalidOperationException("A station name, artist, or song title is missing or too long.");
        return value;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var staging = _path + ".tmp";
        File.WriteAllText(staging, Write(_data), new UTF8Encoding(false));
        if (File.Exists(_path)) File.Replace(staging, _path, null);
        else File.Move(staging, _path);
    }

    private static T Read<T>(string json) where T : class
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return (T?)new DataContractJsonSerializer(typeof(T)).ReadObject(stream) ?? throw new SerializationException();
    }

    private static string Write<T>(T data)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(stream, data);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [DataContract]
    public sealed class RadioPreset
    {
        [DataMember(Name = "slot")] public int Slot { get; set; }
        [DataMember(Name = "stationId")] public string StationId { get; set; } = "";
        [DataMember(Name = "key")] public string Key { get; set; } = "";
    }

    [DataContract]
    public sealed class HeardTrack
    {
        [DataMember(Name = "uri")] public string Uri { get; set; } = "";
        [DataMember(Name = "title")] public string Title { get; set; } = "";
        [DataMember(Name = "artist")] public string Artist { get; set; } = "";
        public override string ToString() => $"{Title} · {Artist}";
    }

    [DataContract]
    private sealed class LibraryFile
    {
        [DataMember] public bool SeenSetup { get; set; }
        [DataMember] public bool HistoryEnabled { get; set; }
        [DataMember] public List<StationFile>? Stations { get; set; } = new();
        [DataMember] public List<RadioPreset>? Presets { get; set; } = new();
        [DataMember] public List<HeardTrack>? History { get; set; } = new();
        [DataMember] public bool MusicMuted { get; set; }
        [DataMember] public bool ControllerEnabled { get; set; }
        [DataMember] public int? LocalVolume { get; set; }
        [DataMember] public RadioListeningMode ListeningMode { get; set; }
        [DataMember] public List<string>? Discoveries { get; set; }
        [DataMember] public List<RecordingCollection>? Recordings { get; set; }
    }

    [DataContract]
    private sealed class RecordingCollection
    {
        [DataMember] public string Channel { get; set; } = "";
        [DataMember] public List<string> Files { get; set; } = new();
    }

    [DataContract]
    private sealed class StationShare
    {
        [DataMember(Name = "version")] public int Version { get; set; }
        [DataMember(Name = "stations")] public List<StationFile>? Stations { get; set; }
    }

    [DataContract]
    private sealed class StationFile
    {
        [DataMember(Name = "id", EmitDefaultValue = false)] public string? Id { get; set; }
        [DataMember(Name = "name")] public string? Name { get; set; }
        [DataMember(Name = "tracks")] public List<TrackFile>? Tracks { get; set; }
    }

    [DataContract]
    private sealed class TrackFile
    {
        [DataMember(Name = "title")] public string? Title { get; set; }
        [DataMember(Name = "artist")] public string? Artist { get; set; }
    }
}
