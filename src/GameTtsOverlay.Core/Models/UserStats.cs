namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Fun usage statistics and counters stored in stats.json.
/// </summary>
public sealed class UserStats
{
    public long TotalPhrasesSpoken { get; set; }
    public long TotalCharactersSpoken { get; set; }
    public long PresetPhrasesSpoken { get; set; }
    public long CustomPhrasesSpoken { get; set; }
    public long EmergencyStopsCount { get; set; }
    public long OverlayOpensCount { get; set; }
    public long CacheHitsCount { get; set; }
    public DateTime FirstLaunchUtc { get; set; } = DateTime.UtcNow;

    public UserStats Clone() => new()
    {
        TotalPhrasesSpoken = TotalPhrasesSpoken,
        TotalCharactersSpoken = TotalCharactersSpoken,
        PresetPhrasesSpoken = PresetPhrasesSpoken,
        CustomPhrasesSpoken = CustomPhrasesSpoken,
        EmergencyStopsCount = EmergencyStopsCount,
        OverlayOpensCount = OverlayOpensCount,
        CacheHitsCount = CacheHitsCount,
        FirstLaunchUtc = FirstLaunchUtc
    };
}
