namespace GameTtsOverlay.Core.Caching;

/// <summary>
/// Thread-safe in-memory LRU cache mapping (text, language, speaker, sampleRate) to WAV bytes.
/// </summary>
public sealed class TtsLruCache
{
    private readonly object _sync = new();
    private readonly Dictionary<TtsCacheKey, LinkedListNode<CacheEntry>> _map = new();
    private readonly LinkedList<CacheEntry> _lruList = new();
    private int _maxItems;
    private long _maxBytes;
    private long _currentBytes;

    public TtsLruCache(int maxItems = 128, long maxBytes = 64L * 1024 * 1024)
    {
        _maxItems = Math.Max(1, maxItems);
        _maxBytes = Math.Max(1024, maxBytes);
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _map.Count;
            }
        }
    }

    public long CurrentBytes
    {
        get
        {
            lock (_sync)
            {
                return _currentBytes;
            }
        }
    }

    public void UpdateLimits(int maxItems, long maxBytes)
    {
        lock (_sync)
        {
            _maxItems = Math.Max(1, maxItems);
            _maxBytes = Math.Max(1024, maxBytes);
            EvictIfNeededLocked();
        }
    }

    public event Action? CacheHit;

    public bool TryGet(TtsCacheKey key, out byte[] wavBytes)
    {
        var hit = false;
        lock (_sync)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                wavBytes = node.Value.WavBytes;
                hit = true;
            }
            else
            {
                wavBytes = Array.Empty<byte>();
            }
        }

        if (hit)
        {
            CacheHit?.Invoke();
        }

        return hit;
    }

    public void Set(TtsCacheKey key, byte[] wavBytes)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        if (wavBytes.Length == 0 || wavBytes.Length > _maxBytes)
        {
            return;
        }

        lock (_sync)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _currentBytes -= existing.Value.WavBytes.Length;
                _lruList.Remove(existing);
                _map.Remove(key);
            }

            var entry = new CacheEntry(key, wavBytes);
            var node = new LinkedListNode<CacheEntry>(entry);
            _lruList.AddFirst(node);
            _map[key] = node;
            _currentBytes += wavBytes.Length;

            EvictIfNeededLocked();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _map.Clear();
            _lruList.Clear();
            _currentBytes = 0;
        }
    }

    private void EvictIfNeededLocked()
    {
        while (_lruList.Count > 0 && (_map.Count > _maxItems || _currentBytes > _maxBytes))
        {
            var tail = _lruList.Last!;
            _lruList.RemoveLast();
            _map.Remove(tail.Value.Key);
            _currentBytes -= tail.Value.WavBytes.Length;
        }
    }

    private sealed record CacheEntry(TtsCacheKey Key, byte[] WavBytes);
}

/// <summary>
/// Composite cache key uniquely identifying a synthesized phrase.
/// </summary>
public readonly record struct TtsCacheKey(
    string Text,
    string Language,
    string Speaker,
    int SampleRate);
