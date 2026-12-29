using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Configuration;

/// <summary>
/// Manages the last N (default 10) non-preset spoken phrases sorted strictly from newest to oldest,
/// deduplicating repeated phrases into x2, x3, ... counters and persisting to configs/history.json.
/// </summary>
public sealed class PhraseHistoryService
{
    public const int DefaultMaxItems = 10;

    private readonly object _sync = new();
    private readonly JsonConfigStore _store;
    private readonly int _maxItems;
    private readonly List<PhraseHistoryItem> _items;

    public PhraseHistoryService(JsonConfigStore store, int maxItems = DefaultMaxItems)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _maxItems = Math.Max(1, maxItems);
        _items = NormalizeLoaded(_store.LoadHistory(), _maxItems);
    }

    public event Action? HistoryChanged;

    public IReadOnlyList<PhraseHistoryItem> GetSnapshot()
    {
        lock (_sync)
        {
            return _items.Select(i => i.Clone()).ToList();
        }
    }

    public void RecordPhrase(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var trimmed = text.Trim();

        lock (_sync)
        {
            var existingIdx = _items.FindIndex(x =>
                string.Equals(x.Text, trimmed, StringComparison.OrdinalIgnoreCase));

            if (existingIdx >= 0)
            {
                var existing = _items[existingIdx];
                _items.RemoveAt(existingIdx);
                existing.Text = trimmed;
                existing.Count = Math.Max(1, existing.Count) + 1;
                existing.LastUsedUtc = DateTime.UtcNow;
                _items.Insert(0, existing);
            }
            else
            {
                _items.Insert(0, new PhraseHistoryItem
                {
                    Text = trimmed,
                    Count = 1,
                    LastUsedUtc = DateTime.UtcNow
                });

                if (_items.Count > _maxItems)
                {
                    _items.RemoveRange(_maxItems, _items.Count - _maxItems);
                }
            }

            _store.SaveHistory(_items);
        }

        HistoryChanged?.Invoke();
    }

    public void Clear()
    {
        lock (_sync)
        {
            _items.Clear();
            _store.SaveHistory(_items);
        }

        HistoryChanged?.Invoke();
    }

    private static List<PhraseHistoryItem> NormalizeLoaded(List<PhraseHistoryItem> raw, int maxItems)
    {
        var result = new List<PhraseHistoryItem>(maxItems);
        foreach (var item in raw)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Text)) continue;
            var trimmed = item.Text.Trim();
            if (result.Any(r => string.Equals(r.Text, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result.Add(new PhraseHistoryItem
            {
                Text = trimmed,
                Count = Math.Max(1, item.Count),
                LastUsedUtc = item.LastUsedUtc
            });

            if (result.Count >= maxItems) break;
        }
        return result;
    }
}
