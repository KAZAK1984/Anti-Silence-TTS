using System.Text.Json.Serialization;
using GameTtsOverlay.Core.Localization;

namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Represents a keyboard shortcut combination with optional modifiers and a Win32 virtual-key code.
/// </summary>
public sealed class HotkeyBinding : IEquatable<HotkeyBinding>
{
    public const int VkMiddleButton = 0x04;
    public const int VkXButton1 = 0x05;
    public const int VkXButton2 = 0x06;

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

    public static bool IsMouseVirtualKey(int vk) =>
        vk is VkMiddleButton or VkXButton1 or VkXButton2;

    /// <summary>
    /// Returns true for Win32 virtual keys whose physical hardware scan codes carry the 0xE0 extended prefix
    /// even when MapVirtualKeyW(..., MAPVK_VK_TO_VSC_EX) omits the 0xE0 high byte (e.g. Insert, Delete, Home,
    /// End, PageUp, PageDown, Arrow keys, NumLock, PrintScreen, Numpad Divide, RCtrl, RAlt, Win/Apps).
    /// Without KEYEVENTF_EXTENDEDKEY, Windows treats e.g. Insert (0x52) as Numpad 0 when NumLock is ON.
    /// </summary>
    public static bool IsExtendedVirtualKey(int vk) => vk is
        0x21 or // VK_PRIOR (PageUp)
        0x22 or // VK_NEXT (PageDown)
        0x23 or // VK_END
        0x24 or // VK_HOME
        0x25 or // VK_LEFT
        0x26 or // VK_UP
        0x27 or // VK_RIGHT
        0x28 or // VK_DOWN
        0x2C or // VK_SNAPSHOT (PrintScreen)
        0x2D or // VK_INSERT
        0x2E or // VK_DELETE
        0x5B or // VK_LWIN
        0x5C or // VK_RWIN
        0x5D or // VK_APPS
        0x6F or // VK_DIVIDE (Numpad /)
        0x90 or // VK_NUMLOCK
        0xA3 or // VK_RCONTROL
        0xA5;   // VK_RMENU (RAlt)

    /// <summary>
    /// Formats a Win32 virtual-key code into a human-readable key label.
    /// </summary>
    public static string FormatVirtualKey(int vk) => vk switch
    {
        VkMiddleButton => "Mouse3 (Middle)",
        VkXButton1 => "Mouse4 (Back)",
        VkXButton2 => "Mouse5 (Forward)",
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
        0x2C => "PrintScreen",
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
        0xA6 => "BrowserBack",
        0xA7 => "BrowserForward",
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
