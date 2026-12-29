using System.Text.Json.Serialization;

namespace GameTtsOverlay.Core.Models;

public enum OverlayColumn
{
    Presets = 0,
    History = 1
}

/// <summary>
/// Represents a single entry in the recent phrases history (non-preset phrases, max 10).
/// </summary>
public sealed class PhraseHistoryItem
{
    public string Text { get; set; } = string.Empty;
    public int Count { get; set; } = 1;
    public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public bool HasRepeatBadge => Count >= 2;

    [JsonIgnore]
    public string RepeatBadgeText => Count >= 2 ? $"x{Count}" : string.Empty;

    public PhraseHistoryItem Clone() => new()
    {
        Text = Text,
        Count = Math.Max(1, Count),
        LastUsedUtc = LastUsedUtc
    };
}
