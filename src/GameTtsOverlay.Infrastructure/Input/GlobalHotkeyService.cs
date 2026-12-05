using System.ComponentModel;
using System.Runtime.InteropServices;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Input;

/// <summary>
/// Registers global system hotkeys using WinAPI RegisterHotKey over a lightweight message-only HWND.
/// Supports overlay toggle, emergency stop, and direct in-game preset phrase hotkeys.
/// Must be created and disposed on a thread running a Win32 message loop (the WPF UI thread).
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int OverlayHotkeyId = 1;
    private const int StopHotkeyId = 2;
    private const int PresetHotkeyBaseId = 1000;

    private readonly Win32Interop.WndProcDelegate _wndProcDelegate;
    private readonly string _className;
    private readonly Dictionary<int, PresetItem> _presetHotkeys = new();

    private nint _hwnd;
    private bool _overlayRegistered;
    private bool _stopRegistered;
    private bool _suspended;
    private bool _disposed;

    private HotkeyBinding _lastOverlayHotkey = new();
    private HotkeyBinding _lastStopHotkey = new();
    private List<PresetItem> _lastPresets = new();
    private bool _lastEnablePresetHotkeys = true;

    public GlobalHotkeyService()
    {
        _wndProcDelegate = WndProc;
        _className = $"GameTtsHotkeyWindow_{Guid.NewGuid():N}";
        CreateMessageWindow();
    }

    public event Action? OverlayHotkeyPressed;
    public event Action? StopHotkeyPressed;
    public event Action<PresetItem>? PresetHotkeyPressed;

    /// <summary>
    /// Temporarily unregisters global hotkeys while the user records a new key combination in Settings
    /// so WM_HOTKEY does not intercept keys before PreviewKeyDown receives them.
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
            ApplyHotkeys(_lastOverlayHotkey, _lastStopHotkey, _lastPresets, _lastEnablePresetHotkeys);
        }
    }

    public (bool OverlayOk, bool StopOk, string? ErrorMessage) ApplyHotkeys(
        HotkeyBinding overlayHotkey,
        HotkeyBinding stopHotkey,
        IEnumerable<PresetItem>? presets = null,
        bool enablePresetHotkeys = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _lastOverlayHotkey = overlayHotkey.Clone();
        _lastStopHotkey = stopHotkey.Clone();
        _lastPresets = presets?.Select(p => p.Clone()).ToList() ?? new List<PresetItem>();
        _lastEnablePresetHotkeys = enablePresetHotkeys;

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
            usedBindings.Add((overlayHotkey.Win32Modifiers, overlayHotkey.VirtualKey));
            overlayOk = Win32Interop.RegisterHotKey(
                _hwnd,
                OverlayHotkeyId,
                overlayHotkey.Win32Modifiers | Win32Interop.MOD_NOREPEAT,
                (uint)overlayHotkey.VirtualKey);
            _overlayRegistered = overlayOk;
            if (!overlayOk)
            {
                errors.Add($"Не удалось зарегистрировать хоткей оверлея ({overlayHotkey.DisplayText}).");
            }
        }

        var stopOk = true;
        if (stopHotkey.IsValid && usedBindings.Add((stopHotkey.Win32Modifiers, stopHotkey.VirtualKey)))
        {
            stopOk = Win32Interop.RegisterHotKey(
                _hwnd,
                StopHotkeyId,
                stopHotkey.Win32Modifiers | Win32Interop.MOD_NOREPEAT,
                (uint)stopHotkey.VirtualKey);
            _stopRegistered = stopOk;
            if (!stopOk)
            {
                errors.Add($"Не удалось зарегистрировать хоткей остановки ({stopHotkey.DisplayText}).");
            }
        }

        if (enablePresetHotkeys && _lastPresets.Count > 0)
        {
            var failedPresets = new List<string>();
            for (var i = 0; i < _lastPresets.Count; i++)
            {
                var preset = _lastPresets[i];
                if (string.IsNullOrWhiteSpace(preset.Text) || preset.Hotkey is not { IsValid: true } hk)
                {
                    continue;
                }

                if (!usedBindings.Add((hk.Win32Modifiers, hk.VirtualKey)))
                {
                    continue;
                }

                var id = PresetHotkeyBaseId + i;
                var ok = Win32Interop.RegisterHotKey(
                    _hwnd,
                    id,
                    hk.Win32Modifiers | Win32Interop.MOD_NOREPEAT,
                    (uint)hk.VirtualKey);

                if (ok)
                {
                    _presetHotkeys[id] = preset;
                }
                else
                {
                    failedPresets.Add(hk.DisplayText);
                }
            }

            if (failedPresets.Count > 0)
            {
                errors.Add($"Заняты хоткеи пресетов: {string.Join(", ", failedPresets)}.");
            }
        }

        return (overlayOk, stopOk, errors.Count > 0 ? string.Join(" ", errors) : null);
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
        if (msg == Win32Interop.WM_HOTKEY)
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

        foreach (var id in _presetHotkeys.Keys)
        {
            Win32Interop.UnregisterHotKey(_hwnd, id);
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
