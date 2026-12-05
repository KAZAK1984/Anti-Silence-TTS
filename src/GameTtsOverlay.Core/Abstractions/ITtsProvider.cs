using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Abstractions;

/// <summary>
/// Input parameters for a TTS synthesis request.
/// </summary>
public sealed record TtsRequest(
    string Text,
    string Language = "ru",
    string Speaker = "aidar",
    int SampleRate = 48000,
    bool Normalize = true);

/// <summary>
/// Unified contract for offline text-to-speech providers.
/// </summary>
public interface ITtsProvider
{
    TtsProviderKind Kind { get; }
    string DisplayName { get; }
    bool IsImplemented { get; }

    /// <summary>
    /// Synthesizes the given request and returns a valid RIFF/WAV byte payload.
    /// </summary>
    Task<byte[]> SynthesizeWavAsync(TtsRequest request, CancellationToken cancellationToken = default);
}
