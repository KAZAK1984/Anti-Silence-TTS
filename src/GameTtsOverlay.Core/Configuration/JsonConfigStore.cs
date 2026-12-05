using System.Text.Encodings.Web;
using System.Text.Json;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Core.Configuration;

/// <summary>
/// Loads and persists appsettings.json and presets.json with readable UTF-8 formatting.
/// </summary>
public sealed class JsonConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string SettingsPath { get; }
    public string PresetsPath { get; }

    public JsonConfigStore(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        SettingsPath = Path.Combine(dir, "appsettings.json");
        PresetsPath = Path.Combine(dir, "presets.json");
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

    private static void EnsureDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
