using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GameTtsOverlay.Infrastructure.SpellCheck;

public readonly record struct MisspelledSpan(int Start, int Length);

/// <summary>
/// Read-only bilingual (ru-RU + en-US) spellchecker backed by Windows native ISpellCheckerFactory.
/// Never auto-corrects or modifies user text — only reports character spans of misspelled words.
/// </summary>
public sealed partial class BilingualSpellCheckService : IDisposable
{
    private static readonly Guid SpellCheckerFactoryClsid = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");

    private static readonly HashSet<string> GamingWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        // English gaming abbreviations & callouts
        "gg", "wp", "ggwp", "gl", "hf", "glhf", "afk", "brb", "ez", "nt", "ns", "gj",
        "mid", "top", "bot", "push", "def", "eco", "hp", "mp", "cd", "ult", "res", "dps",
        "awp", "ct", "tt", "rosh", "roshan", "tp", "ss", "fps", "nerf", "buff", "aggro", "gank",
        // Russian gaming callouts not always present in standard OS dictionary
        "мид", "миду", "пуш", "пушим", "раш", "рашим", "сейв", "эко", "инфа", "инфу",
        "катэ", "тэтэ", "клатч", "деф", "дефаем", "смок", "флэш", "флеш", "молик",
        "плэнт", "дефьюз", "дроп", "бай", "хил", "рес", "ульт", "ульта", "хэпэ", "хп",
        "кадэ", "кд", "гэгэ", "вэпэ", "афк", "изи", "авп", "лут", "бафф", "нерф",
        "агро", "вард", "тэпэ", "тп", "сорри", "плиз", "окей", "тима", "тиммейт", "тиммейты",
        "фраг", "хэдшот", "хедшот", "камбэк", "ротейт", "сплит", "фейк", "кемп", "бейт",
        "аим", "пинг", "эфпээс", "фпс", "дискорд", "прикрой", "перезаряжаюсь"
    };

    private readonly object _whitelistSync = new();
    private readonly HashSet<string> _dynamicWhitelist = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _wordCache = new(StringComparer.Ordinal);
    private ISpellChecker? _ruChecker;
    private ISpellChecker? _enChecker;
    private bool _initialized;
    private bool _disposed;

    public void UpdateLearnedWhitelist(IEnumerable<string> words)
    {
        lock (_whitelistSync)
        {
            _dynamicWhitelist.Clear();
            foreach (var w in words)
            {
                if (!string.IsNullOrWhiteSpace(w))
                {
                    _dynamicWhitelist.Add(w.Trim());
                }
            }
            _wordCache.Clear();
        }
    }

    private bool IsInDynamicWhitelist(string word)
    {
        lock (_whitelistSync)
        {
            return _dynamicWhitelist.Contains(word);
        }
    }

    [GeneratedRegex(@"[\p{L}](?:[\p{L}'’-]*[\p{L}])?", RegexOptions.Compiled)]
    private static partial Regex WordTokenRegex();

    public bool IsRussianAvailable
    {
        get
        {
            EnsureInitialized();
            return _ruChecker is not null;
        }
    }

    public bool IsEnglishAvailable
    {
        get
        {
            EnsureInitialized();
            return _enChecker is not null;
        }
    }

    /// <summary>
    /// Scans text and returns spans of misspelled Russian, English, or mixed-script words.
    /// Does not modify input text in any way.
    /// </summary>
    public IReadOnlyList<MisspelledSpan> FindMisspelledSpans(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<MisspelledSpan>();
        }

        EnsureInitialized();

        var results = new List<MisspelledSpan>();
        foreach (Match match in WordTokenRegex().Matches(text))
        {
            var word = match.Value;
            if (word.Length < 2)
            {
                continue;
            }

            if (GamingWhitelist.Contains(word) || IsInDynamicWhitelist(word))
            {
                continue;
            }

            if (!IsWordValid(word))
            {
                results.Add(new MisspelledSpan(match.Index, match.Length));
            }
        }

        return results;
    }

    private bool IsWordValid(string rawWord)
    {
        var normalized = rawWord.Replace('’', '\'');
        if (_wordCache.TryGetValue(normalized, out var cached))
        {
            return cached;
        }

        var hasCyrillic = false;
        var hasLatin = false;

        foreach (var ch in normalized)
        {
            if (ch is >= 'А' and <= 'я' || ch is 'Ё' or 'ё')
            {
                hasCyrillic = true;
            }
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            {
                hasLatin = true;
            }
        }

        bool isValid;
        if (hasCyrillic && hasLatin)
        {
            // Mixed keyboard layout inside a single word (e.g. Latin 'c' inside a Russian word).
            isValid = false;
        }
        else if (hasCyrillic)
        {
            isValid = _ruChecker is null || CheckWithCom(_ruChecker, normalized);
        }
        else if (hasLatin)
        {
            isValid = _enChecker is null || CheckWithCom(_enChecker, normalized);
        }
        else
        {
            isValid = true;
        }

        if (_wordCache.Count > 4096)
        {
            _wordCache.Clear();
        }
        _wordCache[normalized] = isValid;
        return isValid;
    }

    private static bool CheckWithCom(ISpellChecker checker, string word)
    {
        IEnumSpellingError? errors = null;
        try
        {
            checker.Check(word, out errors);
            if (errors is null) return true;

            var hr = errors.Next(out var errPtr);
            if (errPtr != nint.Zero)
            {
                Marshal.Release(errPtr);
            }

            // S_OK (0) means at least one spelling error was returned; S_FALSE (1) means valid.
            return hr != 0;
        }
        catch
        {
            return true;
        }
        finally
        {
            if (errors is not null && Marshal.IsComObject(errors))
            {
                Marshal.ReleaseComObject(errors);
            }
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized || _disposed) return;
        _initialized = true;

        ISpellCheckerFactory? factory = null;
        try
        {
            var factoryType = Type.GetTypeFromCLSID(SpellCheckerFactoryClsid);
            if (factoryType is null) return;

            factory = Activator.CreateInstance(factoryType) as ISpellCheckerFactory;
            if (factory is null) return;

            factory.IsSupported("ru-RU", out var ruOk);
            if (ruOk)
            {
                factory.CreateSpellChecker("ru-RU", out _ruChecker);
            }

            factory.IsSupported("en-US", out var enOk);
            if (enOk)
            {
                factory.CreateSpellChecker("en-US", out _enChecker);
            }
        }
        catch
        {
            // OS spellcheck facility unavailable — degrade gracefully without crashing.
        }
        finally
        {
            if (factory is not null && Marshal.IsComObject(factory))
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_ruChecker is not null && Marshal.IsComObject(_ruChecker))
        {
            Marshal.ReleaseComObject(_ruChecker);
            _ruChecker = null;
        }

        if (_enChecker is not null && Marshal.IsComObject(_enChecker))
        {
            Marshal.ReleaseComObject(_enChecker);
            _enChecker = null;
        }
    }

    [ComImport]
    [Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        void get_SupportedLanguages(out nint value);
        void IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag, [MarshalAs(UnmanagedType.Bool)] out bool value);
        void CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out ISpellChecker? value);
    }

    [ComImport]
    [Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        void get_LanguageTag(out nint value);
        void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError? value);
    }

    [ComImport]
    [Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig]
        int Next(out nint value);
    }
}
