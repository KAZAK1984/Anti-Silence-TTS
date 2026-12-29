using System.Diagnostics;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Services;
using GameTtsOverlay.Infrastructure.Tts;
using Xunit;
using Xunit.Abstractions;

namespace GameTtsOverlay.Tests;

public class TtsProvidersTests(ITestOutputHelper output)
{
    [Fact]
    public async Task SapiProvider_IsImplemented_SynthesizesRealWav_AndHitsLruCache()
    {
        var cache = new TtsLruCache(maxItems: 16, maxBytes: 16 * 1024 * 1024);
        ITtsProvider provider = new SapiTtsProvider(cache);

        Assert.True(provider.IsImplemented);
        Assert.Equal(TtsProviderKind.WindowsSapi, provider.Kind);

        var voices = SapiTtsProvider.GetInstalledVoices();
        output.WriteLine($"Installed SAPI voices: {string.Join(", ", voices.Select(v => $"{v.Name} ({v.Culture})"))}");
        Assert.NotEmpty(voices);

        var req = new TtsRequest("Проверка связи 2 врага на mid", Language: "ru", Speaker: "default", SampleRate: 48000);
        var wav1 = await provider.SynthesizeWavAsync(req);

        Assert.True(wav1.Length > 2000, $"Expected >2KB WAV from SAPI, got {wav1.Length} bytes");
        Assert.Equal((byte)'R', wav1[0]);
        Assert.Equal((byte)'I', wav1[1]);
        Assert.Equal((byte)'F', wav1[2]);
        Assert.Equal((byte)'F', wav1[3]);

        var sw = Stopwatch.StartNew();
        var wav2 = await provider.SynthesizeWavAsync(req);
        sw.Stop();

        Assert.Same(wav1, wav2);
        Assert.True(sw.ElapsedMilliseconds < 50, $"Expected fast SAPI cache hit, took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void PiperVoiceCatalog_And_ModelManager_ExposeValidVoicesAndAssetStatus()
    {
        var ruVoices = PiperVoiceCatalog.GetVoicesForLanguage("ru");
        var enVoices = PiperVoiceCatalog.GetVoicesForLanguage("en");

        Assert.Equal(4, ruVoices.Count);
        Assert.Equal(3, enVoices.Count);
        Assert.Equal("ru_RU-dmitri-medium", PiperVoiceCatalog.ResolvePiperVoiceId("aidar", "ru"));
        Assert.Equal("en_US-lessac-medium", PiperVoiceCatalog.ResolvePiperVoiceId("en_0", "en"));
        Assert.Equal("ru_RU-irina-medium", PiperVoiceCatalog.ResolvePiperVoiceId("ru_RU-irina-medium", "ru"));

        var manager = new TtsModelManager();
        var sapiStatus = manager.GetAssetStatus(TtsProviderKind.WindowsSapi, "ru", "default");
        Assert.True(sapiStatus.IsReadyToUse);
        Assert.Equal(0, sapiStatus.EstimatedDownloadMb);

        var piperStatus = manager.GetAssetStatus(TtsProviderKind.PiperOnnx, "ru", "ru_RU-dmitri-medium");
        Assert.Equal("ru_RU-dmitri-medium", piperStatus.SpeakerOrVoice);
        Assert.NotNull(piperStatus.WorkerDirectory);
    }

    [Fact]
    public void AppSettings_And_StartupManager_HaveSafeAutoStartDefaults()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.StartWithWindows);
        Assert.Equal(5058, defaults.PiperWorkerPort);

        defaults.StartWithWindows = true;
        defaults.PiperWorkerPort = 5099;
        var clone = defaults.Clone();

        Assert.True(clone.StartWithWindows);
        Assert.Equal(5099, clone.PiperWorkerPort);

        // Verify StartupManagerService reads HKCU Run safely without throwing.
        _ = StartupManagerService.IsRegistered();
    }

    [Fact]
    public async Task PiperOnnxProvider_SynthesizesOnCpu_WithoutTorch_HitsLruCache_AndLeavesZeroProcessLeaks()
    {
        var modelManager = new TtsModelManager();
        var status = modelManager.GetAssetStatus(TtsProviderKind.PiperOnnx, "ru", "ru_RU-dmitri-medium");
        if (!status.IsReadyToUse)
        {
            output.WriteLine("Piper voice ru_RU-dmitri-medium not installed locally; skipping live Piper synthesis check.");
            return;
        }

        // Verify piper_worker.py never imports torch (0 GB VRAM guarantee).
        var piperScript = Path.Combine(status.WorkerDirectory!, "piper_worker.py");
        var scriptText = await File.ReadAllTextAsync(piperScript);
        Assert.DoesNotContain("import torch", scriptText, StringComparison.OrdinalIgnoreCase);

        var cache = new TtsLruCache(maxItems: 16, maxBytes: 16 * 1024 * 1024);
        using var procManager = new PiperProcessManager();
        procManager.Configure(port: 5068, defaultVoice: "ru_RU-dmitri-medium");

        ITtsProvider provider = new PiperOnnxTtsProvider(procManager, cache);
        Assert.True(provider.IsImplemented);
        Assert.Equal(TtsProviderKind.PiperOnnx, provider.Kind);

        var req = new TtsRequest("У нас есть 2 лопаты на пд2", Language: "ru", Speaker: "ru_RU-dmitri-medium");
        var swSynth = Stopwatch.StartNew();
        var wav1 = await provider.SynthesizeWavAsync(req);
        swSynth.Stop();

        output.WriteLine($"Piper WAV synthesized: {wav1.Length / 1024.0:F1} KB in {swSynth.ElapsedMilliseconds} ms (device={procManager.CurrentStatus.Device})");
        Assert.True(wav1.Length > 2000, $"Expected >2KB WAV from Piper, got {wav1.Length} bytes");
        Assert.Equal((byte)'R', wav1[0]);
        Assert.Equal((byte)'I', wav1[1]);
        Assert.Equal((byte)'F', wav1[2]);
        Assert.Equal((byte)'F', wav1[3]);
        Assert.Equal(SileroWorkerState.Ready, procManager.CurrentStatus.State);
        Assert.Equal("cpu", procManager.CurrentStatus.Device);

        var swCache = Stopwatch.StartNew();
        var wav2 = await provider.SynthesizeWavAsync(req);
        swCache.Stop();
        Assert.Same(wav1, wav2);
        Assert.True(swCache.ElapsedMilliseconds < 50, $"Expected fast Piper cache hit, took {swCache.ElapsedMilliseconds} ms");

        var workerPid = procManager.LastWorkerPid;
        Assert.NotNull(workerPid);

        await procManager.StopAsync();
        procManager.Dispose();

        var stillAlive = false;
        try
        {
            using var p = Process.GetProcessById(workerPid.Value);
            stillAlive = !p.HasExited;
        }
        catch (ArgumentException)
        {
            stillAlive = false;
        }

        Assert.False(stillAlive, $"Piper worker python.exe (PID {workerPid}) leaked after Dispose!");
    }
}
