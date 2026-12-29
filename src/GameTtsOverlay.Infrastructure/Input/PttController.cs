using System.Runtime.InteropServices;
using GameTtsOverlay.Core.Logging;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Input;

/// <summary>
/// Controls automated Push-to-Talk (PTT) key/mouse hold and release using WinAPI SendInput
/// with hardware scan codes (including proper 0xE0 extended-key flags) and guaranteed release semantics.
/// </summary>
public sealed class PttController : IDisposable
{
    private readonly object _sync = new();
    private readonly IAppLogger _logger;
    private bool _enabled;
    private int _virtualKey = 0x56;
    private int _preDelayMs = 80;
    private int _postDelayMs = 200;

    private bool _isKeyDown;
    private int _pressedVirtualKey;
    private bool _loggedSendInputFailure;
    private bool _disposed;

    public PttController(IAppLogger? logger = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public bool IsKeyDown
    {
        get
        {
            lock (_sync)
            {
                return _isKeyDown;
            }
        }
    }

    public int ActiveDownVirtualKey
    {
        get
        {
            lock (_sync)
            {
                return _isKeyDown ? _pressedVirtualKey : 0;
            }
        }
    }

    public void Configure(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_sync)
        {
            if (_isKeyDown && (!_enabled || _pressedVirtualKey != settings.PttVirtualKey))
            {
                SendKeyOrMouseInput(_pressedVirtualKey, keyUp: true);
                _isKeyDown = false;
                _pressedVirtualKey = 0;
            }

            _enabled = settings.PttEnabled;
            _virtualKey = settings.PttVirtualKey;
            _preDelayMs = Math.Clamp(settings.PttPreDelayMs, 0, 2000);
            _postDelayMs = Math.Clamp(settings.PttPostDelayMs, 0, 3000);
            _loggedSendInputFailure = false;
        }
    }

    public async Task ExecuteWithPttAsync(Func<CancellationToken, Task> playbackAction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(playbackAction);

        bool enabled;
        int vk;
        int preDelay;
        int postDelay;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            enabled = _enabled && _virtualKey > 0;
            vk = _virtualKey;
            preDelay = _preDelayMs;
            postDelay = _postDelayMs;
        }

        if (!enabled)
        {
            await playbackAction(cancellationToken).ConfigureAwait(false);
            return;
        }

        var pressedHere = false;
        try
        {
            PressKey(vk);
            pressedHere = true;

            if (preDelay > 0)
            {
                await Task.Delay(preDelay, cancellationToken).ConfigureAwait(false);
            }

            await playbackAction(cancellationToken).ConfigureAwait(false);

            if (postDelay > 0)
            {
                await Task.Delay(postDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (pressedHere)
            {
                ReleaseKey(vk);
            }
        }
    }

    public void ForceRelease()
    {
        lock (_sync)
        {
            if (_isKeyDown && _pressedVirtualKey > 0)
            {
                SendKeyOrMouseInput(_pressedVirtualKey, keyUp: true);
                _isKeyDown = false;
                _pressedVirtualKey = 0;
            }
        }
    }

    /// <summary>
    /// Builds the exact Win32 INPUT structure for a keyboard virtual key or mouse button.
    /// Exposed for unit testing (e.g. verifying Insert 0x2D vs Numpad0 0x60 extended scan code flags).
    /// </summary>
    public static bool TryBuildInputPacket(int virtualKey, bool keyUp, out Win32Interop.INPUT input)
    {
        input = default;
        if (virtualKey <= 0)
        {
            return false;
        }

        if (HotkeyBinding.IsMouseVirtualKey(virtualKey))
        {
            return TryBuildMouseInputPacket(virtualKey, keyUp, out input);
        }

        uint scanCode;
        var isExtended = HotkeyBinding.IsExtendedVirtualKey(virtualKey);

        if (virtualKey == 0x2C) // VK_SNAPSHOT (PrintScreen): hardware scan code is 0xE0 0x37
        {
            scanCode = 0x37;
            isExtended = true;
        }
        else
        {
            var mapped = Win32Interop.MapVirtualKeyW((uint)virtualKey, Win32Interop.MAPVK_VK_TO_VSC_EX);
            scanCode = mapped & 0xFF;
            var prefix = (mapped >> 8) & 0xFF;
            if (prefix is 0xE0 or 0xE1)
            {
                isExtended = true;
            }
        }

        if (scanCode == 0)
        {
            return false;
        }

        var flags = Win32Interop.KEYEVENTF_SCANCODE;
        if (isExtended)
        {
            flags |= Win32Interop.KEYEVENTF_EXTENDEDKEY;
        }

        if (keyUp)
        {
            flags |= Win32Interop.KEYEVENTF_KEYUP;
        }

        input = new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_KEYBOARD,
            U = new Win32Interop.InputUnion
            {
                ki = new Win32Interop.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = (ushort)scanCode,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = Win32Interop.PttInjectedExtraInfo
                }
            }
        };
        return true;
    }

    private static bool TryBuildMouseInputPacket(int virtualKey, bool keyUp, out Win32Interop.INPUT input)
    {
        input = default;
        uint flags;
        uint mouseData = 0;

        switch (virtualKey)
        {
            case HotkeyBinding.VkMiddleButton:
                flags = keyUp ? Win32Interop.MOUSEEVENTF_MIDDLEUP : Win32Interop.MOUSEEVENTF_MIDDLEDOWN;
                break;
            case HotkeyBinding.VkXButton1:
                flags = keyUp ? Win32Interop.MOUSEEVENTF_XUP : Win32Interop.MOUSEEVENTF_XDOWN;
                mouseData = Win32Interop.XBUTTON1;
                break;
            case HotkeyBinding.VkXButton2:
                flags = keyUp ? Win32Interop.MOUSEEVENTF_XUP : Win32Interop.MOUSEEVENTF_XDOWN;
                mouseData = Win32Interop.XBUTTON2;
                break;
            default:
                return false;
        }

        input = new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_MOUSE,
            U = new Win32Interop.InputUnion
            {
                mi = new Win32Interop.MOUSEINPUT
                {
                    dx = 0,
                    dy = 0,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = Win32Interop.PttInjectedExtraInfo
                }
            }
        };
        return true;
    }

    private void PressKey(int virtualKey)
    {
        lock (_sync)
        {
            if (_isKeyDown && _pressedVirtualKey != virtualKey)
            {
                SendKeyOrMouseInput(_pressedVirtualKey, keyUp: true);
            }

            SendKeyOrMouseInput(virtualKey, keyUp: false);
            _isKeyDown = true;
            _pressedVirtualKey = virtualKey;
        }
    }

    private void ReleaseKey(int virtualKey)
    {
        lock (_sync)
        {
            if (_isKeyDown)
            {
                SendKeyOrMouseInput(virtualKey, keyUp: true);
                _isKeyDown = false;
                _pressedVirtualKey = 0;
            }
        }
    }

    private void SendKeyOrMouseInput(int virtualKey, bool keyUp)
    {
        if (!TryBuildInputPacket(virtualKey, keyUp, out var input))
        {
            return;
        }

        var sent = Win32Interop.SendInput(1, [input], Marshal.SizeOf<Win32Interop.INPUT>());
        if (sent == 0 && !_loggedSendInputFailure)
        {
            _loggedSendInputFailure = true;
            var err = Marshal.GetLastWin32Error();
            _logger.Warn(
                "PTT",
                $"SendInput returned 0 for key={HotkeyBinding.FormatVirtualKey(virtualKey)} (win32Error={err}; if 5/AccessDenied, target game/Discord is running as Administrator).");
        }
    }

    private void OnProcessExit(object? sender, EventArgs e) => ForceRelease();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        ForceRelease();
    }
}
