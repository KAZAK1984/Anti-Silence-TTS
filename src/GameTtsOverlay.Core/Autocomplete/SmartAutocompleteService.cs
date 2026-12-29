using System.Reflection;
using System.Text.RegularExpressions;
using GameTtsOverlay.Core.Configuration;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Autocomplete;

public sealed record AutocompleteSuggestion(
    int WordStartIndex,
    int WordLength,
    string ReplacementWord,
    string GhostSuffix);

/// <summary>
/// Ultra-fast (< 0.1 ms) inline Ghost-T9 autocomplete engine.
/// Priority order:
///   1) User's personal learned words (Count >= 2 in configs/user_vocab.json)
///   2) Words from the user's active Quick Presets
///   3) Embedded RU + EN + gaming frequency dictionary (with proper 'ё' spellings)
/// </summary>
public sealed partial class SmartAutocompleteService
{
    public const int MinPrefixLength = 2;

    private readonly object _sync = new();
    private readonly List<VocabCandidate> _builtInCandidates;
    private List<VocabCandidate> _userLearnedCandidates = new();
    private List<VocabCandidate> _presetCandidates = new();

    [GeneratedRegex(@"[\p{L}](?:[\p{L}'’-]*[\p{L}])?", RegexOptions.Compiled)]
    private static partial Regex WordTokenRegex();

    public SmartAutocompleteService(UserVocabularyService? userVocab = null, IEnumerable<PresetItem>? presets = null)
    {
        _builtInCandidates = LoadBuiltInDictionary();

        if (userVocab is not null)
        {
            UpdateUserLearnedWords(userVocab.GetLearnedWordsOrdered());
            userVocab.VocabularyChanged += () => UpdateUserLearnedWords(userVocab.GetLearnedWordsOrdered());
        }

        if (presets is not null)
        {
            UpdatePresetWords(presets);
        }
    }

    public int BuiltInWordCount => _builtInCandidates.Count;

    public void UpdateUserLearnedWords(IEnumerable<string> orderedWords)
    {
        var list = new List<VocabCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in orderedWords)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var word = raw.Trim().ToLowerInvariant();
            if (word.Length < 3) continue;
            var norm = NormalizePrefix(word);
            if (seen.Add(norm))
            {
                list.Add(new VocabCandidate(word, norm));
            }
        }

        lock (_sync)
        {
            _userLearnedCandidates = list;
        }
    }

    public void UpdatePresetWords(IEnumerable<PresetItem> presets)
    {
        var list = new List<VocabCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preset in presets)
        {
            if (string.IsNullOrWhiteSpace(preset?.Text)) continue;
            foreach (Match m in WordTokenRegex().Matches(preset.Text))
            {
                var word = m.Value.Trim().ToLowerInvariant();
                if (word.Length < 3) continue;
                var norm = NormalizePrefix(word);
                if (seen.Add(norm))
                {
                    list.Add(new VocabCandidate(word, norm));
                }
            }
        }

        lock (_sync)
        {
            _presetCandidates = list;
        }
    }

    /// <summary>
    /// Computes the single best inline Ghost-T9 suggestion for the word right before caretIndex.
    /// Returns null if prefix is shorter than 2 chars, caret is mid-word, or no longer candidate matches.
    /// </summary>
    public AutocompleteSuggestion? GetSuggestion(string? text, int caretIndex)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (caretIndex < MinPrefixLength || caretIndex > text.Length) return null;

        // Only suggest when the caret is at the end of a word (end of line or followed by whitespace).
        if (caretIndex < text.Length && !char.IsWhiteSpace(text[caretIndex]))
        {
            return null;
        }

        var start = caretIndex;
        while (start > 0 && IsWordChar(text[start - 1]))
        {
            start--;
        }

        var length = caretIndex - start;
        if (length < MinPrefixLength) return null;

        var prefix = text.Substring(start, length);
        if (prefix.Any(ch => !IsWordChar(ch))) return null;

        var normPrefix = NormalizePrefix(prefix);

        List<VocabCandidate> learned;
        List<VocabCandidate> presets;
        lock (_sync)
        {
            learned = _userLearnedCandidates;
            presets = _presetCandidates;
        }

        var best = FindFirstMatch(learned, normPrefix)
                   ?? FindFirstMatch(presets, normPrefix)
                   ?? FindFirstMatch(_builtInCandidates, normPrefix);

        if (best is null)
        {
            return null;
        }

        var replacement = MatchCase(prefix, best.Word);
        var ghostSuffix = replacement[prefix.Length..];
        if (string.IsNullOrEmpty(ghostSuffix))
        {
            return null;
        }

        return new AutocompleteSuggestion(start, length, replacement, ghostSuffix);
    }

    /// <summary>
    /// Applies a suggestion into text, appending a trailing space if one isn't already present.
    /// </summary>
    public static (string NewText, int NewCaretIndex) ApplySuggestion(string text, AutocompleteSuggestion suggestion)
    {
        var before = text[..suggestion.WordStartIndex];
        var afterStart = Math.Min(text.Length, suggestion.WordStartIndex + suggestion.WordLength);
        var after = text[afterStart..];

        var hasFollowingSpace = after.Length > 0 && char.IsWhiteSpace(after[0]);
        if (hasFollowingSpace)
        {
            var newText = before + suggestion.ReplacementWord + after;
            return (newText, before.Length + suggestion.ReplacementWord.Length + 1);
        }
        else
        {
            var newText = before + suggestion.ReplacementWord + " " + after;
            return (newText, before.Length + suggestion.ReplacementWord.Length + 1);
        }
    }

    private static VocabCandidate? FindFirstMatch(List<VocabCandidate> source, string normPrefix)
    {
        for (var i = 0; i < source.Count; i++)
        {
            var cand = source[i];
            if (cand.Normalized.Length > normPrefix.Length &&
                cand.Normalized.StartsWith(normPrefix, StringComparison.Ordinal))
            {
                return cand;
            }
        }
        return null;
    }

    private static bool IsWordChar(char ch) => char.IsLetter(ch) || ch == '-';

    private static string NormalizePrefix(string value) =>
        value.ToLowerInvariant().Replace('ё', 'е');

    private static string MatchCase(string prefix, string candidateLower)
    {
        var hasLetters = false;
        var allUpper = true;
        foreach (var ch in prefix)
        {
            if (char.IsLetter(ch))
            {
                hasLetters = true;
                if (!char.IsUpper(ch))
                {
                    allUpper = false;
                    break;
                }
            }
        }

        if (hasLetters && allUpper && prefix.Length >= 2)
        {
            return candidateLower.ToUpperInvariant();
        }

        if (prefix.Length > 0 && char.IsUpper(prefix[0]))
        {
            return char.ToUpperInvariant(candidateLower[0]) + candidateLower[1..];
        }

        return candidateLower;
    }

    private static List<VocabCandidate> LoadBuiltInDictionary()
    {
        var result = new List<VocabCandidate>(4500);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var asm = Assembly.GetExecutingAssembly();
        const string resourceName = "GameTtsOverlay.Core.Autocomplete.Dictionaries.ru_en_freq.txt";

        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return result;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var word = line.Trim().ToLowerInvariant();
            if (word.Length < 3) continue;
            var norm = NormalizePrefix(word);
            if (seen.Add(norm))
            {
                result.Add(new VocabCandidate(word, norm));
            }
        }

        return result;
    }

    private sealed record VocabCandidate(string Word, string Normalized);
}
