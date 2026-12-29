using System.Text.RegularExpressions;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Configuration;

/// <summary>
/// Tracks words typed by the user in configs/user_vocab.json.
/// A word must be used at least LearnedMinCount (2) times before entering Ghost-T9
/// and the spellcheck whitelist, filtering out accidental one-off typos automatically.
/// </summary>
public sealed partial class UserVocabularyService
{
    public const int LearnedMinCount = 2;
    public const int MaxStoredEntries = 2000;

    private readonly object _sync = new();
    private readonly JsonConfigStore _store;
    private readonly Dictionary<string, UserVocabEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"[\p{L}](?:[\p{L}'’-]*[\p{L}])?", RegexOptions.Compiled)]
    private static partial Regex WordRegex();

    public UserVocabularyService(JsonConfigStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        foreach (var entry in _store.LoadUserVocab())
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Word)) continue;
            var clean = entry.Word.Trim().ToLowerInvariant();
            if (!IsEligibleWord(clean)) continue;
            var key = NormalizeKey(clean);
            if (!_entries.TryGetValue(key, out var existing) || entry.Count > existing.Count)
            {
                _entries[key] = new UserVocabEntry
                {
                    Word = clean,
                    Count = Math.Max(1, entry.Count),
                    LastUsedUtc = entry.LastUsedUtc
                };
            }
        }
    }

    public event Action? VocabularyChanged;

    public int LearnedWordCount
    {
        get
        {
            lock (_sync)
            {
                return _entries.Values.Count(e => e.Count >= LearnedMinCount);
            }
        }
    }

    /// <summary>
    /// Returns all learned words (Count >= 2) ordered by highest usage frequency, then most recent.
    /// </summary>
    public IReadOnlyList<string> GetLearnedWordsOrdered()
    {
        lock (_sync)
        {
            return _entries.Values
                .Where(e => e.Count >= LearnedMinCount)
                .OrderByDescending(e => e.Count)
                .ThenByDescending(e => e.LastUsedUtc)
                .Select(e => e.Word)
                .ToList();
        }
    }

    public void RecordPhraseWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        var changed = false;
        var learnedUpdated = false;
        var now = DateTime.UtcNow;

        lock (_sync)
        {
            foreach (Match match in WordRegex().Matches(text))
            {
                var word = match.Value.Trim().ToLowerInvariant();
                if (!IsEligibleWord(word)) continue;

                var key = NormalizeKey(word);
                if (_entries.TryGetValue(key, out var existing))
                {
                    var wasLearned = existing.Count >= LearnedMinCount;
                    existing.Count++;
                    existing.LastUsedUtc = now;
                    // Prefer the spelling containing 'ё' if the user explicitly typed it.
                    if (word.Contains('ё') && !existing.Word.Contains('ё'))
                    {
                        existing.Word = word;
                    }
                    if (!wasLearned && existing.Count >= LearnedMinCount)
                    {
                        learnedUpdated = true;
                    }
                    else if (wasLearned)
                    {
                        learnedUpdated = true;
                    }
                }
                else
                {
                    _entries[key] = new UserVocabEntry
                    {
                        Word = word,
                        Count = 1,
                        LastUsedUtc = now
                    };
                }

                changed = true;
            }

            if (changed)
            {
                TrimIfNeededLocked();
                _store.SaveUserVocab(_entries.Values
                    .OrderByDescending(e => e.Count)
                    .ThenByDescending(e => e.LastUsedUtc));
            }
        }

        if (learnedUpdated)
        {
            VocabularyChanged?.Invoke();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            _store.SaveUserVocab(Array.Empty<UserVocabEntry>());
        }

        VocabularyChanged?.Invoke();
    }

    private void TrimIfNeededLocked()
    {
        if (_entries.Count <= MaxStoredEntries) return;

        var victims = _entries
            .OrderBy(kv => kv.Value.Count)
            .ThenBy(kv => kv.Value.LastUsedUtc)
            .Take(_entries.Count - MaxStoredEntries)
            .Select(kv => kv.Key)
            .ToList();

        foreach (var k in victims)
        {
            _entries.Remove(k);
        }
    }

    private static bool IsEligibleWord(string word)
    {
        if (word.Length is < 3 or > 24) return false;

        var hasCyrillic = false;
        var hasLatin = false;
        foreach (var ch in word)
        {
            if (ch is >= 'а' and <= 'я' or 'ё')
            {
                hasCyrillic = true;
            }
            else if (ch is >= 'a' and <= 'z')
            {
                hasLatin = true;
            }
        }

        // Reject mixed-script words (e.g. accidental layout mix) and pure symbols.
        return hasCyrillic ^ hasLatin;
    }

    private static string NormalizeKey(string word) => word.Replace('ё', 'е');
}
