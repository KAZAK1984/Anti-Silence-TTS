using System.Text.Json.Serialization;

namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Supported TTS backend provider types.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TtsProviderKind
{
    SileroSidecar = 0,
    WindowsSapi = 1,
    PiperOnnx = 2
}
