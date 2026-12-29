using System.Text.Encodings.Web;
using System.Text.Json;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Configuration;

/// <summary>
/// Loads and persists appsettings.json, presets.json, and stats.json inside the 'configs' subfolder.
/// </summary>
public sealed class JsonConfigStore
{
    public const string ConfigFolderName = "configs";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string BaseDirectory { get; }
    public string ConfigDirectory { get; }
    public string SettingsPath { get; }
    public string PresetsPath { get; }
    public string StatsPath { get; }
    public string HistoryPath { get; }
    public string UserVocabPath { get; }

    public JsonConfigStore(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        BaseDirectory = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        ConfigDirectory = Path.Combine(BaseDirectory, ConfigFolderName);
        Directory.CreateDirectory(ConfigDirectory);

        SettingsPath = Path.Combine(ConfigDirectory, "appsettings.json");
        PresetsPath = Path.Combine(ConfigDirectory, "presets.json");
        StatsPath = Path.Combine(ConfigDirectory, "stats.json");
        HistoryPath = Path.Combine(ConfigDirectory, "history.json");
        UserVocabPath = Path.Combine(ConfigDirectory, "user_vocab.json");

        MigrateLegacyRootFilesIfNeeded();
    }

    public AppSettings LoadSettings()
    {
        if (!File.Exists(SettingsPath))
        {
            var defaults = new AppSettings();
            SaveSettings(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        EnsureDirectory(SettingsPath);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsPath, json);
    }

    public List<PresetItem> LoadPresets(string? defaultLanguage = null)
    {
        if (!File.Exists(PresetsPath))
        {
            var defaults = PresetItem.CreateDefaults(defaultLanguage);
            SavePresets(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(PresetsPath);
            var items = JsonSerializer.Deserialize<List<PresetItem>>(json, JsonOptions);
            return items is { Count: > 0 } ? items : PresetItem.CreateDefaults(defaultLanguage);
        }
        catch
        {
            return PresetItem.CreateDefaults(defaultLanguage);
        }
    }

    public void SavePresets(IEnumerable<PresetItem> presets)
    {
        ArgumentNullException.ThrowIfNull(presets);
        EnsureDirectory(PresetsPath);
        var json = JsonSerializer.Serialize(presets.ToList(), JsonOptions);
        File.WriteAllText(PresetsPath, json);
    }

    public UserStats LoadStats()
    {
        if (!File.Exists(StatsPath))
        {
            var fresh = new UserStats();
            SaveStats(fresh);
            return fresh;
        }

        try
        {
            var json = File.ReadAllText(StatsPath);
            return JsonSerializer.Deserialize<UserStats>(json, JsonOptions) ?? new UserStats();
        }
        catch
        {
            return new UserStats();
        }
    }

    public void SaveStats(UserStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        EnsureDirectory(StatsPath);
        var json = JsonSerializer.Serialize(stats, JsonOptions);
        File.WriteAllText(StatsPath, json);
    }

    public List<PhraseHistoryItem> LoadHistory()
    {
        if (!File.Exists(HistoryPath))
        {
            return new List<PhraseHistoryItem>();
        }

        try
        {
            var json = File.ReadAllText(HistoryPath);
            return JsonSerializer.Deserialize<List<PhraseHistoryItem>>(json, JsonOptions)
                   ?? new List<PhraseHistoryItem>();
        }
        catch
        {
            return new List<PhraseHistoryItem>();
        }
    }

    public void SaveHistory(IEnumerable<PhraseHistoryItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        EnsureDirectory(HistoryPath);
        var json = JsonSerializer.Serialize(items.ToList(), JsonOptions);
        File.WriteAllText(HistoryPath, json);
    }

    public List<UserVocabEntry> LoadUserVocab()
    {
        if (!File.Exists(UserVocabPath))
        {
            return new List<UserVocabEntry>();
        }

        try
        {
            var json = File.ReadAllText(UserVocabPath);
            return JsonSerializer.Deserialize<List<UserVocabEntry>>(json, JsonOptions)
                   ?? new List<UserVocabEntry>();
        }
        catch
        {
            return new List<UserVocabEntry>();
        }
    }

    public void SaveUserVocab(IEnumerable<UserVocabEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        EnsureDirectory(UserVocabPath);
        var json = JsonSerializer.Serialize(entries.ToList(), JsonOptions);
        File.WriteAllText(UserVocabPath, json);
    }

    private void MigrateLegacyRootFilesIfNeeded()
    {
        TryMoveLegacyFile("appsettings.json", SettingsPath);
        TryMoveLegacyFile("presets.json", PresetsPath);
        TryMoveLegacyFile("stats.json", StatsPath);
        TryMoveLegacyFile("history.json", HistoryPath);
        TryMoveLegacyFile("user_vocab.json", UserVocabPath);
    }

    private void TryMoveLegacyFile(string fileName, string destinationPath)
    {
        var legacyPath = Path.Combine(BaseDirectory, fileName);
        if (!File.Exists(legacyPath)) return;

        try
        {
            if (!File.Exists(destinationPath))
            {
                File.Move(legacyPath, destinationPath);
            }
            else
            {
                File.Delete(legacyPath);
            }
        }
        catch
        {
        }
    }

    private static void EnsureDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
