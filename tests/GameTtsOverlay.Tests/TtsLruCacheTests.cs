using GameTtsOverlay.Core.Caching;
using Xunit;

namespace GameTtsOverlay.Tests;

public class TtsLruCacheTests
{
    [Fact]
    public void TryGet_ReturnsHitForSameKey_AndMissForDifferentSpeakerOrLang()
    {
        var cache = new TtsLruCache(maxItems: 10, maxBytes: 1024 * 1024);
        var wav = new byte[] { 1, 2, 3, 4 };
        var key = new TtsCacheKey("привет", "ru", "aidar", 48000);

        cache.Set(key, wav);

        Assert.True(cache.TryGet(key, out var hit));
        Assert.Same(wav, hit);

        Assert.False(cache.TryGet(new TtsCacheKey("привет", "ru", "baya", 48000), out _));
        Assert.False(cache.TryGet(new TtsCacheKey("привет", "en", "aidar", 48000), out _));
    }

    [Fact]
    public void Set_EvictsLeastRecentlyUsedByMaxItems()
    {
        var cache = new TtsLruCache(maxItems: 2, maxBytes: 1024 * 1024);
        var k1 = new TtsCacheKey("one", "ru", "aidar", 48000);
        var k2 = new TtsCacheKey("two", "ru", "aidar", 48000);
        var k3 = new TtsCacheKey("three", "ru", "aidar", 48000);

        cache.Set(k1, [1]);
        cache.Set(k2, [2]);

        // Touch k1 so k2 becomes least recently used.
        Assert.True(cache.TryGet(k1, out _));

        cache.Set(k3, [3]);

        Assert.True(cache.TryGet(k1, out _));
        Assert.False(cache.TryGet(k2, out _));
        Assert.True(cache.TryGet(k3, out _));
    }

    [Fact]
    public void Set_EvictsOldEntriesWhenMaxBytesExceeded()
    {
        var cache = new TtsLruCache(maxItems: 10, maxBytes: 1200);
        var k1 = new TtsCacheKey("a", "ru", "aidar", 48000);
        var k2 = new TtsCacheKey("b", "ru", "aidar", 48000);

        cache.Set(k1, new byte[700]);
        cache.Set(k2, new byte[700]);

        Assert.False(cache.TryGet(k1, out _));
        Assert.True(cache.TryGet(k2, out _));
        Assert.Equal(700, cache.CurrentBytes);
    }
}
