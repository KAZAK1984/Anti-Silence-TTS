using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Tts;

/// <summary>
/// Stub provider for Piper ONNX offline models. Not implemented in this release.
/// </summary>
public sealed class PiperOnnxTtsProvider : ITtsProvider
{
    public TtsProviderKind Kind => TtsProviderKind.PiperOnnx;
    public string DisplayName => "Piper ONNX (Не реализовано)";
    public bool IsImplemented => false;

    public Task<byte[]> SynthesizeWavAsync(TtsRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Провайдер Piper ONNX не реализован. Используйте Silero GPU Sidecar.");
}
