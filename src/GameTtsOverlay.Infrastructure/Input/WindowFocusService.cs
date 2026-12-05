namespace GameTtsOverlay.Infrastructure.Input;

/// <summary>
/// Captures the foreground game window HWND before showing the overlay and restores focus
/// immediately after the user submits or cancels, preventing borderless games from losing input.
/// </summary>
public sealed class WindowFocusService
{
    private nint _savedHwnd;

    public void CaptureActiveGameWindow()
    {
        var hwnd = Win32Interop.GetForegroundWindow();
        if (hwnd == nint.Zero)
        {
            return;
        }

        Win32Interop.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != (uint)Environment.ProcessId)
        {
            _savedHwnd = hwnd;
        }
    }

    public void RestoreGameWindowFocus()
    {
        var hwnd = _savedHwnd;
        if (hwnd == nint.Zero || !Win32Interop.IsWindow(hwnd))
        {
            return;
        }

        Win32Interop.SetForegroundWindow(hwnd);
    }
}
