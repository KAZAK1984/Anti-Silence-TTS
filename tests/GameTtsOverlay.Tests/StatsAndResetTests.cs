using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Core.Configuration;
using GameTtsOverlay.Core.Logging;
using GameTtsOverlay.Core.Models;
using Xunit;

namespace GameTtsOverlay.Tests;

public sealed class StatsAndResetTests
{
    [Fact]
    public void StatsTracker_RecordsMetrics_PersistsInsideConfigsFolder_AndResetsCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"anti_silence_stats_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var store = new JsonConfigStore(tempDir);
            Assert.Equal(Path.Combine(tempDir, "configs"), store.ConfigDirectory);
            Assert.Equal(Path.Combine(tempDir, "configs", "appsettings.json"), store.SettingsPath);
            Assert.Equal(Path.Combine(tempDir, "configs", "presets.json"), store.PresetsPath);
            Assert.Equal(Path.Combine(tempDir, "configs", "stats.json"), store.StatsPath);

            var tracker = new StatsTrackerService(store);

            tracker.RecordPhrase("Враг на миду", isPreset: true);
            tracker.RecordPhrase("Иду на точку А", isPreset: false);
            tracker.RecordCacheHit();
            tracker.RecordCacheHit();
            tracker.RecordOverlayOpen();
            tracker.RecordEmergencyStop();

            var snap = tracker.GetSnapshot();
            Assert.Equal(2, snap.TotalPhrasesSpoken);
            Assert.Equal("Враг на миду".Length + "Иду на точку А".Length, snap.TotalCharactersSpoken);
            Assert.Equal(1, snap.PresetPhrasesSpoken);
            Assert.Equal(1, snap.CustomPhrasesSpoken);
            Assert.Equal(2, snap.CacheHitsCount);
            Assert.Equal(1, snap.OverlayOpensCount);
            Assert.Equal(1, snap.EmergencyStopsCount);

            // Reload from disk via a new tracker instance
            var reloadedTracker = new StatsTrackerService(store);
            var reloaded = reloadedTracker.GetSnapshot();
            Assert.Equal(2, reloaded.TotalPhrasesSpoken);
            Assert.Equal(2, reloaded.CacheHitsCount);

            // Full reset zeroes all counters
            reloadedTracker.ResetAll();
            var afterReset = store.LoadStats();
            Assert.Equal(0, afterReset.TotalPhrasesSpoken);
            Assert.Equal(0, afterReset.TotalCharactersSpoken);
            Assert.Equal(0, afterReset.PresetPhrasesSpoken);
            Assert.Equal(0, afterReset.CustomPhrasesSpoken);
            Assert.Equal(0, afterReset.CacheHitsCount);
            Assert.Equal(0, afterReset.OverlayOpensCount);
            Assert.Equal(0, afterReset.EmergencyStopsCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonConfigStore_MigratesLegacyRootFilesIntoConfigsSubfolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"anti_silence_migrate_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var legacySettings = Path.Combine(tempDir, "appsettings.json");
            File.WriteAllText(legacySettings, """{ "firstRunCompleted": true, "uiLanguage": "en", "speaker": "en_5" }""");

            var store = new JsonConfigStore(tempDir);
            Assert.False(File.Exists(legacySettings));
            Assert.True(File.Exists(store.SettingsPath));

            var loaded = store.LoadSettings();
            Assert.True(loaded.FirstRunCompleted);
            Assert.Equal("en", loaded.UiLanguage);
            Assert.Equal("en_5", loaded.Speaker);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FileAppLogger_WritesStructuredEntriesInsideLogsFolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"anti_silence_logs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var logger = new FileAppLogger(tempDir);
            Assert.Equal(Path.Combine(tempDir, "logs"), logger.LogsDirectory);
            Assert.Equal(Path.Combine(tempDir, "logs", "anti-silence.log"), logger.LogFilePath);

            logger.Info("Config", "Parameters updated: speaker=aidar->xenia");
            logger.Info("TTS", "Model synthesized WAV (lang=ru, speaker=xenia, elapsed=120ms)");
            logger.Error("Worker", "Test error", new InvalidOperationException("Boom"));

            var content = File.ReadAllText(logger.LogFilePath);
            Assert.Contains("[INFO] [Config] Parameters updated: speaker=aidar->xenia", content);
            Assert.Contains("[INFO] [TTS] Model synthesized WAV", content);
            Assert.Contains("[ERROR] [Worker] Test error | InvalidOperationException: Boom", content);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void HotkeyBinding_SupportsMouseSideAndMiddleButtons()
    {
        Assert.True(HotkeyBinding.IsMouseVirtualKey(HotkeyBinding.VkMiddleButton));
        Assert.True(HotkeyBinding.IsMouseVirtualKey(HotkeyBinding.VkXButton1));
        Assert.True(HotkeyBinding.IsMouseVirtualKey(HotkeyBinding.VkXButton2));
        Assert.False(HotkeyBinding.IsMouseVirtualKey(0x54));

        Assert.Equal("Mouse3 (Middle)", HotkeyBinding.FormatVirtualKey(HotkeyBinding.VkMiddleButton));
        Assert.Equal("Mouse4 (Back)", HotkeyBinding.FormatVirtualKey(HotkeyBinding.VkXButton1));
        Assert.Equal("Mouse5 (Forward)", HotkeyBinding.FormatVirtualKey(HotkeyBinding.VkXButton2));

        var combo = new HotkeyBinding(HotkeyBinding.VkXButton1, alt: true);
        Assert.Equal("Alt + Mouse4 (Back)", combo.DisplayText);
    }

    [Fact]
    public void TtsLruCache_FiresCacheHitEvent_OnlyOnActualHits()
    {
        var cache = new TtsLruCache(maxItems: 10, maxBytes: 1024 * 1024);
        var hits = 0;
        cache.CacheHit += () => hits++;

        var key = new TtsCacheKey("привет", "ru", "aidar", 48000);
        Assert.False(cache.TryGet(key, out _));
        Assert.Equal(0, hits);

        cache.Set(key, new byte[] { 1, 2, 3, 4 });
        Assert.True(cache.TryGet(key, out _));
        Assert.True(cache.TryGet(key, out _));
        Assert.Equal(2, hits);
    }

    [Fact]
    public void AppSettings_FirstRunCompleted_DefaultsFalse_ClonesAndPersists()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"anti_silence_firstrun_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var store = new JsonConfigStore(tempDir);
            var initial = store.LoadSettings();
            Assert.False(initial.FirstRunCompleted);

            initial.FirstRunCompleted = true;
            initial.UiLanguage = "en";
            var cloned = initial.Clone();
            Assert.True(cloned.FirstRunCompleted);

            store.SaveSettings(cloned);
            var reloaded = store.LoadSettings();
            Assert.True(reloaded.FirstRunCompleted);
            Assert.Equal("en", reloaded.UiLanguage);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
