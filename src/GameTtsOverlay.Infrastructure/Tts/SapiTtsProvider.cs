using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Tts;

/// <summary>
/// Stub provider for Windows SAPI (System.Speech). Not implemented in this release.
/// </summary>
public sealed class SapiTtsProvider : ITtsProvider
{
    public TtsProviderKind Kind => TtsProviderKind.WindowsSapi;
    public string DisplayName => "Windows SAPI (Не реализовано)";
    public bool IsImplemented => false;

    public Task<byte[]> SynthesizeWavAsync(TtsRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Провайдер Windows SAPI не реализован. Используйте Silero GPU Sidecar.");
}
