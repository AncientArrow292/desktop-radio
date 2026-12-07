using System.Collections.Generic;

namespace GtaRadio.Core;

/// <summary>
/// The observed in-game radio-strip order. This is deliberately data-only so
/// the order can be revised without coupling it to Spotify or the UI.
/// </summary>
public static class RadioStationCatalog
{
    public static IReadOnlyList<RadioStation> All { get; } = new RadioStation[]
    {
        new("afrobank-fm", "Afrobank FM", 1),
        new("back-country-radio", "Back Country Radio", 2),
        new("the-chamber-106-6", "The Chamber 106.6", 3),
        new("circoloco-records-radio", "Circoloco Records Radio", 4),
        new("cocoteo-fm", "Cocoteo FM", 5),
        new("dirty-south-classics", "Dirty South Classics", 6),
        new("emotion-98-3", "Emotion 98.3", 7),
        new("flash-fm", "Flash FM", 8),
        new("gloriana-blues-radio", "Gloriana Blues Radio", 9),
        new("honey-fm", "Honey FM", 10),
        new("kaleidoscope-fm", "Kaleidoscope FM", 11),
        new("leonida-jazz-radio", "Leonida Jazz Radio", 12),
        new("radio-la-ola", "Radio La Ola", 13),
        new("radio-on-u", "Radio On-U", 14),
        new("stockyard-fm", "Stockyard FM", 15),
        new("symphony-fm", "Symphony FM", 16),
        new("the-wipe", "The Wipe", 17, RadioStationKind.Talk),
        new("vcrr", "VCRR", 18),
        new("vice-city-fm", "Vice City FM", 19),
        new("v-rock", "V-Rock", 20),
        new("wktt", "WKTT", 21, RadioStationKind.Talk),
        new("worldwide-fm", "Worldwide FM", 22)
    };
}

