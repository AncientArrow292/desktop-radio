using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;


namespace GtaRadio.Core;

public static class RadioManifestLoader
{
    public static IReadOnlyList<RadioStation> LoadStations(string? manifestPath = null)
    {
        var path = manifestPath ?? Path.Combine(AppContext.BaseDirectory, "data", "radio-manifest.json");
        if (!File.Exists(path))
        {
            return RadioStationCatalog.All;
        }

        try
        {
            var serializer = new DataContractJsonSerializer(typeof(RadioManifestDto));
            using var stream = File.OpenRead(path);
            var manifest = serializer.ReadObject(stream) as RadioManifestDto;
            var catalogOrder = RadioStationCatalog.All.ToDictionary(station => station.Id, station => station.Order, StringComparer.OrdinalIgnoreCase);
            var stations = manifest?.Stations?
                .Where(station => !string.IsNullOrWhiteSpace(station.Id) && !string.IsNullOrWhiteSpace(station.DisplayName))
                .Select(station =>
                {
                    var loaded = ToStation(station);
                    return catalogOrder.TryGetValue(loaded.Id, out var order)
                        ? loaded with { Order = order }
                        : loaded;
                })
                .OrderBy(station => catalogOrder.TryGetValue(station.Id, out var order) ? order : station.Order)
                .ToList();

            return stations is { Count: > 0 } ? stations : RadioStationCatalog.All;
        }
        catch (Exception)
        {
            return RadioStationCatalog.All;
        }
    }

    private static RadioStation ToStation(RadioStationDto station)
    {
        var tracks = station.Tracks?
            .Where(track => !string.IsNullOrWhiteSpace(track.Title))
            .Select(track => new RadioTrack(track.Artist?.Trim() ?? string.Empty, track.Title!.Trim()))
            .ToArray() ?? Array.Empty<RadioTrack>();

        var kind = string.Equals(station.Kind, "Talk", StringComparison.OrdinalIgnoreCase)
            ? RadioStationKind.Talk
            : RadioStationKind.Music;

        return new RadioStation(
            station.Id.Trim(),
            station.DisplayName.Trim(),
            station.Order,
            kind,
            tracks,
            station.Artwork);
    }

    [DataContract]
    private sealed class RadioManifestDto
    {
        [DataMember(Name = "stations")]
        public List<RadioStationDto>? Stations { get; set; }
    }

    [DataContract]
    private sealed class RadioStationDto
    {
        [DataMember(Name = "id")]
        public string Id { get; set; } = string.Empty;
        [DataMember(Name = "displayName")]
        public string DisplayName { get; set; } = string.Empty;
        [DataMember(Name = "order")]
        public int Order { get; set; }
        [DataMember(Name = "kind")]
        public string Kind { get; set; } = "Music";
        [DataMember(Name = "artwork")]
        public string? Artwork { get; set; }
        [DataMember(Name = "tracks")]
        public List<RadioTrackDto>? Tracks { get; set; }
    }

    [DataContract]
    private sealed class RadioTrackDto
    {
        [DataMember(Name = "artist")]
        public string? Artist { get; set; }
        [DataMember(Name = "title")]
        public string? Title { get; set; }
    }
}
