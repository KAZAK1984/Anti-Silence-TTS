using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Tts;
using Xunit;

namespace GameTtsOverlay.Tests;

public class TtsProvidersTests
{
    [Fact]
    public async Task SapiStub_ReportsNotImplementedAndThrowsNotSupported()
    {
        ITtsProvider provider = new SapiTtsProvider();
        Assert.False(provider.IsImplemented);
        Assert.Equal(TtsProviderKind.WindowsSapi, provider.Kind);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            provider.SynthesizeWavAsync(new TtsRequest("тест")));
    }

    [Fact]
    public async Task PiperStub_ReportsNotImplementedAndThrowsNotSupported()
    {
        ITtsProvider provider = new PiperOnnxTtsProvider();
        Assert.False(provider.IsImplemented);
        Assert.Equal(TtsProviderKind.PiperOnnx, provider.Kind);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            provider.SynthesizeWavAsync(new TtsRequest("тест")));
    }
}
