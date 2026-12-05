using System.Diagnostics;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Infrastructure.Tts;
using Xunit;

namespace GameTtsOverlay.Tests;

public class SileroIntegrationTests
{
    [Fact]
    public async Task SileroSidecar_SynthesizesOnGpu_HitsLruCache_AndLeavesZeroProcessLeaksOnDispose()
    {
        var repoRoot = FindRepoRoot();
        var venvPython = Path.Combine(repoRoot, "worker", ".venv", "Scripts", "python.exe");
        var modelPath = Path.Combine(repoRoot, "worker", "models", "v5_ru.pt");

        if (!File.Exists(venvPython) || !File.Exists(modelPath))
        {
            return;
        }

        var cache = new TtsLruCache(maxItems: 16, maxBytes: 16 * 1024 * 1024);
        using var manager = new SileroProcessManager();
        manager.Configure(port: 5069, defaultLanguage: "ru", device: "auto");

        var provider = new SileroSidecarTtsProvider(manager, cache);
        var req = new TtsRequest("2 врага на mid, push! gg", Language: "ru", Speaker: "aidar", SampleRate: 48000);

        byte[] wav1 = await provider.SynthesizeWavAsync(req);
        Assert.True(wav1.Length > 1000);
        Assert.Equal((byte)'R', wav1[0]);
        Assert.Equal((byte)'I', wav1[1]);
        Assert.Equal((byte)'F', wav1[2]);
        Assert.Equal((byte)'F', wav1[3]);
        Assert.Equal(SileroWorkerState.Ready, manager.CurrentStatus.State);
        Assert.Equal("cuda", manager.CurrentStatus.Device);

        var sw = Stopwatch.StartNew();
        byte[] wav2 = await provider.SynthesizeWavAsync(req);
        sw.Stop();
        Assert.Same(wav1, wav2);
        Assert.True(sw.ElapsedMilliseconds < 50, $"Expected fast cache hit, took {sw.ElapsedMilliseconds} ms");

        // Verify extended SSML prosody voice profiles ("robot" and "aidar_bass") synthesize cleanly.
        byte[] robotWav = await provider.SynthesizeWavAsync(
            new TtsRequest("робот на связи", Language: "ru", Speaker: "robot", SampleRate: 48000));
        Assert.True(robotWav.Length > 1000);
        Assert.Equal((byte)'R', robotWav[0]);

        byte[] bassWav = await provider.SynthesizeWavAsync(
            new TtsRequest("проверка баса", Language: "ru", Speaker: "aidar_bass", SampleRate: 48000));
        Assert.True(bassWav.Length > 1000);
        Assert.Equal((byte)'R', bassWav[0]);

        var workerPid = manager.LastWorkerPid;
        Assert.NotNull(workerPid);

        await manager.StopAsync();
        manager.Dispose();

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

        Assert.False(stillAlive, $"Worker python.exe (PID {workerPid}) leaked after Dispose!");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Anti-Silence.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Anti-Silence.slnx");
    }
}
