using System.ComponentModel;
using System.Runtime.InteropServices;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Input;

/// <summary>
/// Registers global system hotkeys using WinAPI RegisterHotKey (keyboard) and an on-demand
/// WH_MOUSE_LL hook (only when Mouse3 / Mouse4 / Mouse5 side buttons are bound) over a message-only HWND.
/// Must be created and disposed on a thread running a Win32 message loop (the WPF UI thread).
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int OverlayHotkeyId = 1;
    private const int StopHotkeyId = 2;
    private const int PresetHotkeyBaseId = 1000;

    private readonly Win32Interop.WndProcDelegate _wndProcDelegate;
    private readonly Win32Interop.LowLevelMouseProc _mouseProcDelegate;
    private readonly string _className;
    private readonly Dictionary<int, PresetItem> _presetHotkeys = new();
    private readonly List<(int Id, HotkeyBinding Binding)> _mouseBindings = new();

    private nint _hwnd;
    private nint _mouseHookHandle;
    private bool _overlayRegistered;
    private bool _stopRegistered;
    private bool _suspended;
    private bool _disposed;

    private HotkeyBinding _lastOverlayHotkey = new();
    private HotkeyBinding _lastStopHotkey = new();
    private List<PresetItem> _lastPresets = new();
    private bool _lastEnablePresetHotkeys = true;
    private int? _lastReservedPttVirtualKey;

    public GlobalHotkeyService()
    {
        _wndProcDelegate = WndProc;
        _mouseProcDelegate = MouseHookProc;
        _className = $"GameTtsHotkeyWindow_{Guid.NewGuid():N}";
        CreateMessageWindow();
    }

    public event Action? OverlayHotkeyPressed;
    public event Action? StopHotkeyPressed;
    public event Action<PresetItem>? PresetHotkeyPressed;

    /// <summary>
    /// Temporarily unregisters global hotkeys while the user records a new key or mouse combination in Settings
    /// so WM_HOTKEY / WH_MOUSE_LL does not fire actions while capturing.
    /// </summary>
    public void SetSuspended(bool suspended)
    {
        if (_disposed || _suspended == suspended) return;
        _suspended = suspended;

        if (_suspended)
        {
            UnregisterAll();
        }
        else
        {
            ApplyHotkeys(_lastOverlayHotkey, _lastStopHotkey, _lastPresets, _lastEnablePresetHotkeys, _lastReservedPttVirtualKey);
        }
    }

    public (bool OverlayOk, bool StopOk, string? ErrorMessage) ApplyHotkeys(
        HotkeyBinding overlayHotkey,
        HotkeyBinding stopHotkey,
        IEnumerable<PresetItem>? presets = null,
        bool enablePresetHotkeys = true,
        int? reservedPttVirtualKey = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _lastOverlayHotkey = overlayHotkey.Clone();
        _lastStopHotkey = stopHotkey.Clone();
        _lastPresets = presets?.Select(p => p.Clone()).ToList() ?? new List<PresetItem>();
        _lastEnablePresetHotkeys = enablePresetHotkeys;
        _lastReservedPttVirtualKey = reservedPttVirtualKey;

        if (_suspended)
        {
            return (true, true, null);
        }

        UnregisterAll();
        var errors = new List<string>();
        var usedBindings = new HashSet<(uint Modifiers, int VirtualKey)>();

        var overlayOk = true;
        if (overlayHotkey.IsValid)
        {
            if (ConflictsWithPtt(overlayHotkey, reservedPttVirtualKey))
            {
                overlayOk = false;
                errors.Add($"Хоткей оверлея ({overlayHotkey.DisplayText}) совпадает с клавишей PTT и отключён во избежание зацикливания.");
            }
            else
            {
                usedBindings.Add((overlayHotkey.Win32Modifiers, overlayHotkey.VirtualKey));
                overlayOk = TryRegisterSingleBinding(OverlayHotkeyId, overlayHotkey, ref _overlayRegistered);
                if (!overlayOk)
                {
                    errors.Add($"Не удалось зарегистрировать хоткей оверлея ({overlayHotkey.DisplayText}).");
                }
            }
        }

        var stopOk = true;
        if (stopHotkey.IsValid && usedBindings.Add((stopHotkey.Win32Modifiers, stopHotkey.VirtualKey)))
        {
            if (ConflictsWithPtt(stopHotkey, reservedPttVirtualKey))
            {
                stopOk = false;
                errors.Add($"Хоткей остановки ({stopHotkey.DisplayText}) совпадает с клавишей PTT и отключён.");
            }
            else
            {
                stopOk = TryRegisterSingleBinding(StopHotkeyId, stopHotkey, ref _stopRegistered);
                if (!stopOk)
                {
                    errors.Add($"Не удалось зарегистрировать хоткей остановки ({stopHotkey.DisplayText}).");
                }
            }
        }

        if (enablePresetHotkeys && _lastPresets.Count > 0)
        {
            var failedPresets = new List<string>();
            var pttConflictingPresets = new List<string>();
            for (var i = 0; i < _lastPresets.Count; i++)
            {
                var preset = _lastPresets[i];
                if (string.IsNullOrWhiteSpace(preset.Text) || preset.Hotkey is not { IsValid: true } hk)
                {
                    continue;
                }

                if (ConflictsWithPtt(hk, reservedPttVirtualKey))
                {
                    pttConflictingPresets.Add(hk.DisplayText);
                    continue;
                }

                if (!usedBindings.Add((hk.Win32Modifiers, hk.VirtualKey)))
                {
                    continue;
                }

                var id = PresetHotkeyBaseId + i;
                var dummyKeyboardFlag = false;
                var ok = TryRegisterSingleBinding(id, hk, ref dummyKeyboardFlag);
                if (ok)
                {
                    _presetHotkeys[id] = preset;
                }
                else
                {
                    failedPresets.Add(hk.DisplayText);
                }
            }

            if (pttConflictingPresets.Count > 0)
            {
                errors.Add($"Хоткеи пресетов совпадают с клавишей PTT ({string.Join(", ", pttConflictingPresets.Distinct())}) и пропущены во избежание зацикливания.");
            }

            if (failedPresets.Count > 0)
            {
                errors.Add($"Заняты хоткеи пресетов: {string.Join(", ", failedPresets)}.");
            }
        }

        if (_mouseBindings.Count > 0)
        {
            EnsureMouseHookInstalled(errors);
        }

        return (overlayOk, stopOk, errors.Count > 0 ? string.Join(" ", errors) : null);
    }

    private static bool ConflictsWithPtt(HotkeyBinding binding, int? reservedPttVirtualKey) =>
        reservedPttVirtualKey is > 0 &&
        binding.IsValid &&
        binding.Win32Modifiers == 0 &&
        binding.VirtualKey == reservedPttVirtualKey.Value;

    private bool TryRegisterSingleBinding(int id, HotkeyBinding binding, ref bool keyboardRegisteredFlag)
    {
        if (HotkeyBinding.IsMouseVirtualKey(binding.VirtualKey))
        {
            _mouseBindings.Add((id, binding.Clone()));
            keyboardRegisteredFlag = false;
            return true;
        }

        var ok = Win32Interop.RegisterHotKey(
            _hwnd,
            id,
            binding.Win32Modifiers | Win32Interop.MOD_NOREPEAT,
            (uint)binding.VirtualKey);
        keyboardRegisteredFlag = ok;
        return ok;
    }

    private void EnsureMouseHookInstalled(List<string> errors)
    {
        if (_mouseHookHandle != nint.Zero) return;

        var hMod = Win32Interop.GetModuleHandleW(null);
        _mouseHookHandle = Win32Interop.SetWindowsHookExW(
            Win32Interop.WH_MOUSE_LL,
            _mouseProcDelegate,
            hMod,
            0);

        if (_mouseHookHandle == nint.Zero)
        {
            errors.Add("Не удалось активировать перехват боковых кнопок мыши (WH_MOUSE_LL).");
        }
    }

    private nint MouseHookProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && !_suspended && _mouseBindings.Count > 0)
        {
            var msg = (int)wParam;
            if (msg is Win32Interop.WM_XBUTTONDOWN or Win32Interop.WM_MBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                if (info.dwExtraInfo != Win32Interop.PttInjectedExtraInfo)
                {
                    var vk = msg == Win32Interop.WM_MBUTTONDOWN
                        ? HotkeyBinding.VkMiddleButton
                        : ((info.mouseData >> 16) & 0xFFFF) switch
                        {
                            Win32Interop.XBUTTON1 => HotkeyBinding.VkXButton1,
                            Win32Interop.XBUTTON2 => HotkeyBinding.VkXButton2,
                            _ => 0
                        };

                    if (vk > 0)
                    {
                        var alt = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_MENU) & 0x8000) != 0;
                        var ctrl = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_CONTROL) & 0x8000) != 0;
                        var shift = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_SHIFT) & 0x8000) != 0;
                        var win = ((Win32Interop.GetAsyncKeyState(Win32Interop.VK_LWIN) |
                                    Win32Interop.GetAsyncKeyState(Win32Interop.VK_RWIN)) & 0x8000) != 0;

                        for (var i = 0; i < _mouseBindings.Count; i++)
                        {
                            var entry = _mouseBindings[i];
                            if (entry.Binding.Matches(vk, alt, ctrl, shift, win))
                            {
                                _ = Win32Interop.PostMessageW(_hwnd, Win32Interop.WM_APP_MOUSE_HOTKEY, entry.Id, nint.Zero);
                                break;
                            }
                        }
                    }
                }
            }
        }

        return Win32Interop.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private void CreateMessageWindow()
    {
        var hInstance = Win32Interop.GetModuleHandleW(null);
        var wc = new Win32Interop.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            lpszClassName = _className
        };

        if (Win32Interop.RegisterClassExW(ref wc) == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to register hotkey window class.");
        }

        _hwnd = Win32Interop.CreateWindowExW(
            0,
            _className,
            "GameTtsHotkeySink",
            0,
            0, 0, 0, 0,
            Win32Interop.HWND_MESSAGE,
            nint.Zero,
            hInstance,
            nint.Zero);

        if (_hwnd == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create hotkey message-only window.");
        }
    }

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg is Win32Interop.WM_HOTKEY or Win32Interop.WM_APP_MOUSE_HOTKEY)
        {
            var id = wParam.ToInt32();
            if (id == OverlayHotkeyId)
            {
                OverlayHotkeyPressed?.Invoke();
                return nint.Zero;
            }

            if (id == StopHotkeyId)
            {
                StopHotkeyPressed?.Invoke();
                return nint.Zero;
            }

            if (_presetHotkeys.TryGetValue(id, out var preset))
            {
                PresetHotkeyPressed?.Invoke(preset);
                return nint.Zero;
            }
        }

        return Win32Interop.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void UnregisterAll()
    {
        if (_mouseHookHandle != nint.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = nint.Zero;
        }
        _mouseBindings.Clear();

        if (_hwnd == nint.Zero) return;

        if (_overlayRegistered)
        {
            Win32Interop.UnregisterHotKey(_hwnd, OverlayHotkeyId);
            _overlayRegistered = false;
        }

        if (_stopRegistered)
        {
            Win32Interop.UnregisterHotKey(_hwnd, StopHotkeyId);
            _stopRegistered = false;
        }

        foreach (var (id, preset) in _presetHotkeys)
        {
            if (preset.Hotkey is { } hk && !HotkeyBinding.IsMouseVirtualKey(hk.VirtualKey))
            {
                Win32Interop.UnregisterHotKey(_hwnd, id);
            }
        }
        _presetHotkeys.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        UnregisterAll();
        if (_hwnd != nint.Zero)
        {
            Win32Interop.DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }
    }
}
