using System.Text.Json.Serialization;
using GameTtsOverlay.Core.Localization;

namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Represents a keyboard shortcut combination with optional modifiers and a Win32 virtual-key code.
/// </summary>
public sealed class HotkeyBinding : IEquatable<HotkeyBinding>
{
    public bool Alt { get; set; }
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public bool Win { get; set; }
    public int VirtualKey { get; set; }

    public HotkeyBinding()
    {
    }

    public HotkeyBinding(int virtualKey, bool alt = false, bool ctrl = false, bool shift = false, bool win = false)
    {
        VirtualKey = virtualKey;
        Alt = alt;
        Ctrl = ctrl;
        Shift = shift;
        Win = win;
    }

    [JsonIgnore]
    public bool IsValid => VirtualKey > 0;

    [JsonIgnore]
    public uint Win32Modifiers
    {
        get
        {
            uint mod = 0;
            if (Alt) mod |= 0x0001;
            if (Ctrl) mod |= 0x0002;
            if (Shift) mod |= 0x0004;
            if (Win) mod |= 0x0008;
            return mod;
        }
    }

    [JsonIgnore]
    public string DisplayText
    {
        get
        {
            if (!IsValid)
            {
                return LocalizationService.Instance.Get("Common.Unassigned");
            }

            var parts = new List<string>(5);
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            parts.Add(FormatVirtualKey(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    public HotkeyBinding Clone() => new(VirtualKey, Alt, Ctrl, Shift, Win);

    public bool Matches(int virtualKey, bool alt, bool ctrl, bool shift, bool win) =>
        IsValid &&
        VirtualKey == virtualKey &&
        Alt == alt &&
        Ctrl == ctrl &&
        Shift == shift &&
        Win == win;

    public bool Equals(HotkeyBinding? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Alt == other.Alt &&
               Ctrl == other.Ctrl &&
               Shift == other.Shift &&
               Win == other.Win &&
               VirtualKey == other.VirtualKey;
    }

    public override bool Equals(object? obj) => Equals(obj as HotkeyBinding);

    public override int GetHashCode() => HashCode.Combine(Alt, Ctrl, Shift, Win, VirtualKey);

    public override string ToString() => DisplayText;

    /// <summary>
    /// Formats a Win32 virtual-key code into a human-readable key label.
    /// </summary>
    public static string FormatVirtualKey(int vk) => vk switch
    {
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"Num {vk - 0x60}",
        >= 0x70 and <= 0x87 => $"F{vk - 0x70 + 1}",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x14 => "CapsLock",
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
        0x6A => "Num *",
        0x6B => "Num +",
        0x6D => "Num -",
        0x6E => "Num .",
        0x6F => "Num /",
        0xA0 => "LShift",
        0xA1 => "RShift",
        0xA2 => "LCtrl",
        0xA3 => "RCtrl",
        0xA4 => "LAlt",
        0xA5 => "RAlt",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => $"VK_0x{vk:X2}"
    };
}
