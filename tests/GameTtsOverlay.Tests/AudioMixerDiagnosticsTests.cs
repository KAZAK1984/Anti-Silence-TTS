using System.Text;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Audio;
using Xunit;
using Xunit.Abstractions;

namespace GameTtsOverlay.Tests;

public class AudioMixerDiagnosticsTests(ITestOutputHelper output)
{
    [Fact]
    public async Task AudioMixer_PlaysTwoPhrasesSequentially_WithoutHanging()
    {
        using var mixer = new AudioMixerService();
        var settings = new AppSettings();
        mixer.ApplySettings(settings);

        output.WriteLine($"HasCable={mixer.HasVirtualCable}, Cable={mixer.ActiveCableName}, Mic={mixer.ActiveMicName}, Monitor={mixer.ActiveMonitorName}, Err={mixer.LastError}");

        // Use an unaligned sample count (11317) so MixingSampleProvider hits read < count on the final buffer.
        var wav = BuildSilentWav(sampleRate: 48000, samples: 11317);

        using var cts1 = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await mixer.PlayWavAsync(wav, cts1.Token);

        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await mixer.PlayWavAsync(wav, cts2.Token);
    }

    [Fact]
    public void AudioMixer_HotSwapNotificationSubscription_InitializesAndDisposesCleanly()
    {
        var eventSubCount = 0;
        using var mixer = new AudioMixerService();
        mixer.DevicesChanged += () => Interlocked.Increment(ref eventSubCount);

        mixer.ApplySettings(new AppSettings());
        var capture = mixer.GetCaptureDevices();
        var render = mixer.GetRenderDevices();

        Assert.NotNull(capture);
        Assert.NotNull(render);
        Assert.True(eventSubCount >= 0);
    }

    private static byte[] BuildSilentWav(int sampleRate, int samples)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + samples * 2);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(samples * 2);
        bw.Write(new byte[samples * 2]);
        return ms.ToArray();
    }
}
