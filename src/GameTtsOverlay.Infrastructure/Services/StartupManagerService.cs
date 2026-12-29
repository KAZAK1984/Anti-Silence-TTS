using GameTtsOverlay.Core.Logging;
using Microsoft.Win32;

namespace GameTtsOverlay.Infrastructure.Services;

/// <summary>
/// Manages per-user Windows auto-start via HKCU\Software\Microsoft\Windows\CurrentVersion\Run
/// (no Administrator privileges required). Off by default.
/// </summary>
public static class StartupManagerService
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string AppValueName = "Anti-Silence";

    public static bool IsRegistered(string? expectedExePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var raw = key?.GetValue(AppValueName) as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(expectedExePath))
            {
                return true;
            }

            var cleaned = raw.Trim().Trim('"');
            return string.Equals(cleaned, expectedExePath.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, string? exePath = null, IAppLogger? logger = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
            if (key is null)
            {
                return false;
            }

            if (enabled)
            {
                var target = string.IsNullOrWhiteSpace(exePath) ? Environment.ProcessPath : exePath;
                if (string.IsNullOrWhiteSpace(target))
                {
                    return false;
                }

                var quoted = $"\"{target.Trim()}\"";
                key.SetValue(AppValueName, quoted, RegistryValueKind.String);
                logger?.Info("Startup", $"Windows auto-start enabled ({quoted}).");
            }
            else
            {
                if (key.GetValue(AppValueName) is not null)
                {
                    key.DeleteValue(AppValueName, throwOnMissingValue: false);
                    logger?.Info("Startup", "Windows auto-start disabled.");
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            logger?.Warn("Startup", $"Failed to update Windows auto-start registry entry: {ex.Message}");
            return false;
        }
    }
}
