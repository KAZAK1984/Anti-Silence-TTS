using System.Text.Json.Serialization;

namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Represents a quick-select phrase preset shown inside the overlay.
/// </summary>
public sealed class PresetItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public HotkeyBinding? Hotkey { get; set; }

    [JsonIgnore]
    public string HotkeyDisplay => Hotkey is { IsValid: true } ? Hotkey.DisplayText : "—";

    public PresetItem Clone() => new()
    {
        Id = Id,
        Title = Title,
        Text = Text,
        Hotkey = Hotkey?.Clone()
    };

    public static List<PresetItem> CreateDefaults(string? language = "ru")
    {
        var isEnglish = !string.IsNullOrWhiteSpace(language) &&
                        language.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

        if (isEnglish)
        {
            return
            [
                new PresetItem { Id = "p1", Title = "Enemy on mid", Text = "Enemy on mid", Hotkey = new HotkeyBinding('1', alt: true) },
                new PresetItem { Id = "p2", Title = "Pushing site B", Text = "Pushing site B", Hotkey = new HotkeyBinding('2', alt: true) },
                new PresetItem { Id = "p3", Title = "Need backup", Text = "Need backup", Hotkey = new HotkeyBinding('3', alt: true) },
                new PresetItem { Id = "p4", Title = "Saving", Text = "Saving", Hotkey = new HotkeyBinding('4', alt: true) },
                new PresetItem { Id = "p5", Title = "Info on the last one?", Text = "Info on the last one?", Hotkey = new HotkeyBinding('5', alt: true) },
                new PresetItem { Id = "p6", Title = "Reloading, cover me", Text = "Reloading, cover me", Hotkey = new HotkeyBinding('6', alt: true) },
                new PresetItem { Id = "p7", Title = "Smoke out", Text = "Smoke out", Hotkey = new HotkeyBinding('7', alt: true) },
                new PresetItem { Id = "p8", Title = "Nice shot!", Text = "Nice shot!", Hotkey = new HotkeyBinding('8', alt: true) },
                new PresetItem { Id = "p9", Title = "GG WP", Text = "GG WP", Hotkey = new HotkeyBinding('9', alt: true) }
            ];
        }

        return
        [
            new PresetItem { Id = "p1", Title = "Враг на миду", Text = "Враг на миду", Hotkey = new HotkeyBinding('1', alt: true) },
            new PresetItem { Id = "p2", Title = "Пушим точку Б", Text = "Пушим точку Б", Hotkey = new HotkeyBinding('2', alt: true) },
            new PresetItem { Id = "p3", Title = "Нужна помощь", Text = "Нужна помощь", Hotkey = new HotkeyBinding('3', alt: true) },
            new PresetItem { Id = "p4", Title = "Ухожу на сейв", Text = "Ухожу на сейв", Hotkey = new HotkeyBinding('4', alt: true) },
            new PresetItem { Id = "p5", Title = "Инфа по последнему?", Text = "Инфа по последнему?", Hotkey = new HotkeyBinding('5', alt: true) },
            new PresetItem { Id = "p6", Title = "Перезаряжаюсь, прикрой", Text = "Перезаряжаюсь, прикрой", Hotkey = new HotkeyBinding('6', alt: true) },
            new PresetItem { Id = "p7", Title = "Смок кинул", Text = "Смок кинул", Hotkey = new HotkeyBinding('7', alt: true) },
            new PresetItem { Id = "p8", Title = "Красава, хорош!", Text = "Красава, хорош!", Hotkey = new HotkeyBinding('8', alt: true) },
            new PresetItem { Id = "p9", Title = "Гэгэ вэпэ", Text = "Гэгэ вэпэ", Hotkey = new HotkeyBinding('9', alt: true) }
        ];
    }
}
