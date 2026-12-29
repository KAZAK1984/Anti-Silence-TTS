namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Persisted entry in configs/user_vocab.json tracking how often a user types a word.
/// Once Count >= 2, the word is promoted to top-priority Ghost-T9 autocomplete and spellcheck whitelist.
/// </summary>
public sealed class UserVocabEntry
{
    public string Word { get; set; } = string.Empty;
    public int Count { get; set; } = 1;
    public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;

    public UserVocabEntry Clone() => new()
    {
        Word = Word,
        Count = Math.Max(1, Count),
        LastUsedUtc = LastUsedUtc
    };
}
