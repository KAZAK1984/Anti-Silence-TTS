using System.Globalization;
using System.Text.Json;

namespace GameTtsOverlay.Core.Localization;

/// <summary>
/// File-backed localization manager loading string tables from Locales/{lang}.json
/// with automatic fallback to Russian ("ru") and key names.
/// </summary>
public sealed class LocalizationService
{
    private readonly string _localesDirectory;
    private Dictionary<string, string> _fallbackStrings = new(StringComparer.Ordinal);
    private Dictionary<string, string> _activeStrings = new(StringComparer.Ordinal);

    public static LocalizationService Instance { get; private set; } = new(Path.Combine(AppContext.BaseDirectory, "Locales"));

    public LocalizationService(string localesDirectory)
    {
        _localesDirectory = localesDirectory;
        _fallbackStrings = LoadDictionaryFile(Path.Combine(_localesDirectory, "ru.json"));
        _activeStrings = _fallbackStrings;
    }

    public string CurrentLanguage { get; private set; } = "ru";

    public event Action<string>? LanguageChanged;

    public static void InitializeGlobal(string localesDirectory, string initialLanguage)
    {
        var svc = new LocalizationService(localesDirectory);
        Instance = svc;
        svc.SetLanguage(initialLanguage);
    }

    public void SetLanguage(string? languageCode)
    {
        var normalized = NormalizeCode(languageCode);
        var path = Path.Combine(_localesDirectory, $"{normalized}.json");
        var loaded = LoadDictionaryFile(path);

        if (loaded.Count == 0 && normalized != "ru")
        {
            normalized = "ru";
            loaded = _fallbackStrings;
        }

        CurrentLanguage = normalized;
        _activeStrings = loaded.Count > 0 ? loaded : _fallbackStrings;
        LanguageChanged?.Invoke(CurrentLanguage);
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (_activeStrings.TryGetValue(key, out var val)) return val;
        if (_fallbackStrings.TryGetValue(key, out var fb)) return fb;
        return key;
    }

    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }
        catch
        {
            return template;
        }
    }

    public IReadOnlyDictionary<string, string> GetAllStrings()
    {
        if (_activeStrings.Count == 0) return _fallbackStrings;
        var merged = new Dictionary<string, string>(_fallbackStrings, StringComparer.Ordinal);
        foreach (var kvp in _activeStrings)
        {
            merged[kvp.Key] = kvp.Value;
        }
        return merged;
    }

    public static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "ru";
        var trimmed = code.Trim().ToLowerInvariant();
        return trimmed.StartsWith("en", StringComparison.Ordinal) ? "en" : "ru";
    }

    private static Dictionary<string, string> LoadDictionaryFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            var json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                   ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
