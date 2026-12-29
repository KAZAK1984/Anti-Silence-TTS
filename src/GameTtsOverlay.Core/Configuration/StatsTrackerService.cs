using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Configuration;

/// <summary>
/// Thread-safe tracker for fun usage metrics persisted in stats.json.
/// </summary>
public sealed class StatsTrackerService
{
    private readonly object _sync = new();
    private readonly JsonConfigStore _store;
    private UserStats _stats;

    public StatsTrackerService(JsonConfigStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _stats = _store.LoadStats();
    }

    public event Action? StatsChanged;

    public UserStats GetSnapshot()
    {
        lock (_sync)
        {
            return _stats.Clone();
        }
    }

    public void RecordPhrase(string text, bool isPreset)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        lock (_sync)
        {
            _stats.TotalPhrasesSpoken++;
            _stats.TotalCharactersSpoken += text.Trim().Length;
            if (isPreset)
            {
                _stats.PresetPhrasesSpoken++;
            }
            else
            {
                _stats.CustomPhrasesSpoken++;
            }
            _store.SaveStats(_stats);
        }

        StatsChanged?.Invoke();
    }

    public void RecordEmergencyStop()
    {
        lock (_sync)
        {
            _stats.EmergencyStopsCount++;
            _store.SaveStats(_stats);
        }

        StatsChanged?.Invoke();
    }

    public void RecordOverlayOpen()
    {
        lock (_sync)
        {
            _stats.OverlayOpensCount++;
            _store.SaveStats(_stats);
        }

        StatsChanged?.Invoke();
    }

    public void RecordCacheHit()
    {
        lock (_sync)
        {
            _stats.CacheHitsCount++;
            _store.SaveStats(_stats);
        }

        StatsChanged?.Invoke();
    }

    public void ResetAll()
    {
        lock (_sync)
        {
            _stats = new UserStats { FirstLaunchUtc = DateTime.UtcNow };
            _store.SaveStats(_stats);
        }

        StatsChanged?.Invoke();
    }
}
