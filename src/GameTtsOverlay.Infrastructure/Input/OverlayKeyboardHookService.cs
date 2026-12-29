using System.Runtime.InteropServices;
using System.Text;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Input;

public sealed record OverlayHookKeyEvent(
    int VirtualKey,
    uint ScanCode,
    bool Alt,
    bool Ctrl,
    bool Shift,
    bool Win,
    string? Text);

/// <summary>
/// Temporary WH_KEYBOARD_LL hook installed strictly while OverlayWindow is visible in No-Activate mode.
/// Swallows typed keys so the underlying game never receives movement/ability inputs while typing,
/// lets already-held game keys release cleanly on KEYUP, and preserves native Windows RU/EN layout switching.
/// </summary>
public sealed class OverlayKeyboardHookService : IDisposable
{
    private readonly Win32Interop.LowLevelKeyboardProc _hookProcDelegate;
    private readonly HashSet<int> _swallowedDownVks = new();
    private nint _hookHandle;
    private HotkeyBinding? _passThroughStopHotkey;
    private bool _disposed;

    public OverlayKeyboardHookService()
    {
        _hookProcDelegate = HookCallback;
    }

    public bool IsActive => _hookHandle != nint.Zero;

    public event Action<OverlayHookKeyEvent>? KeyDownIntercepted;

    public void Start(HotkeyBinding? passThroughStopHotkey = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _passThroughStopHotkey = passThroughStopHotkey?.Clone();

        if (_hookHandle != nint.Zero) return;

        _swallowedDownVks.Clear();
        var hMod = Win32Interop.GetModuleHandleW(null);
        _hookHandle = Win32Interop.SetWindowsHookExW(
            Win32Interop.WH_KEYBOARD_LL,
            _hookProcDelegate,
            hMod,
            0);
    }

    public void Stop()
    {
        _swallowedDownVks.Clear();
        if (_hookHandle != nint.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = nint.Zero;
        }
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0 || _hookHandle == nint.Zero)
        {
            return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var msg = (int)wParam;
        var isKeyDown = msg is Win32Interop.WM_KEYDOWN or Win32Interop.WM_SYSKEYDOWN;
        var isKeyUp = msg is Win32Interop.WM_KEYUP or Win32Interop.WM_SYSKEYUP;

        if (!isKeyDown && !isKeyUp)
        {
            return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
        if (info.dwExtraInfo == Win32Interop.PttInjectedExtraInfo)
        {
            return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var vk = (int)info.vkCode;

        // Always allow pure modifier & lock keys through so Windows tracks shift/ctrl/alt/layout switches (Alt+Shift / Ctrl+Shift / Win+Space).
        if (IsModifierOrLockKey(vk))
        {
            return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (isKeyUp)
        {
            // Only swallow KEYUP for keys we swallowed on KEYDOWN; keys already held in-game (e.g. W) release cleanly!
            if (_swallowedDownVks.Remove(vk))
            {
                return (nint)1;
            }

            return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var alt = IsKeyPressed(Win32Interop.VK_MENU);
        var ctrl = IsKeyPressed(Win32Interop.VK_CONTROL);
        var shift = IsKeyPressed(Win32Interop.VK_SHIFT);
        var win = IsKeyPressed(Win32Interop.VK_LWIN) || IsKeyPressed(Win32Interop.VK_RWIN);

        // Allow Alt+Tab and Win+Space (Windows language switcher) and the user's Emergency Stop hotkey through.
        if ((alt && vk == Win32Interop.VK_TAB) ||
            (win && vk == Win32Interop.VK_SPACE) ||
            (_passThroughStopHotkey is { IsValid: true } stopHk && stopHk.Matches(vk, alt, ctrl, shift, win)))
        {
            return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        string? text = null;
        if (!ctrl && !alt && !win)
        {
            text = TranslateToUnicode(vk, info.scanCode, shift);
        }

        _swallowedDownVks.Add(vk);
        KeyDownIntercepted?.Invoke(new OverlayHookKeyEvent(vk, info.scanCode, alt, ctrl, shift, win, text));
        return (nint)1;
    }

    private static bool IsModifierOrLockKey(int vk) => vk is
        Win32Interop.VK_SHIFT or Win32Interop.VK_LSHIFT or Win32Interop.VK_RSHIFT or
        Win32Interop.VK_CONTROL or Win32Interop.VK_LCONTROL or Win32Interop.VK_RCONTROL or
        Win32Interop.VK_MENU or Win32Interop.VK_LMENU or Win32Interop.VK_RMENU or
        Win32Interop.VK_LWIN or Win32Interop.VK_RWIN or
        Win32Interop.VK_CAPITAL or Win32Interop.VK_NUMLOCK;

    private static bool IsKeyPressed(int vk) => (Win32Interop.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static string? TranslateToUnicode(int vk, uint scanCode, bool shift)
    {
        // Ignore control/navigation VKs that should be handled structurally rather than inserted as text.
        if (vk is 0x08 or 0x09 or 0x0D or 0x1B or 0x2E or (>= 0x21 and <= 0x28) or (>= 0x70 and <= 0x87))
        {
            return null;
        }

        var keyState = new byte[256];
        if (shift)
        {
            keyState[Win32Interop.VK_SHIFT] = 0x80;
            keyState[Win32Interop.VK_LSHIFT] = 0x80;
        }

        if ((Win32Interop.GetKeyState(Win32Interop.VK_CAPITAL) & 0x0001) != 0)
        {
            keyState[Win32Interop.VK_CAPITAL] = 0x01;
        }

        if ((Win32Interop.GetKeyState(Win32Interop.VK_NUMLOCK) & 0x0001) != 0)
        {
            keyState[Win32Interop.VK_NUMLOCK] = 0x01;
        }

        var fgHwnd = Win32Interop.GetForegroundWindow();
        var fgThread = fgHwnd != nint.Zero ? Win32Interop.GetWindowThreadProcessId(fgHwnd, out _) : 0;
        var hkl = Win32Interop.GetKeyboardLayout(fgThread);
        if (hkl == nint.Zero)
        {
            hkl = Win32Interop.GetKeyboardLayout(0);
        }

        var sb = new StringBuilder(8);
        const uint flagPreserveKeyboardState = 0x0004;
        var count = Win32Interop.ToUnicodeEx((uint)vk, scanCode, keyState, sb, sb.Capacity, flagPreserveKeyboardState, hkl);
        if (count <= 0)
        {
            return null;
        }

        var raw = sb.ToString(0, Math.Min(count, sb.Length));
        if (string.IsNullOrEmpty(raw) || char.IsControl(raw[0]))
        {
            return null;
        }

        return raw;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
