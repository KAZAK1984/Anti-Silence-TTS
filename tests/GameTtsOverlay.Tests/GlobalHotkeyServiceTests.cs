using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Input;
using Xunit;

namespace GameTtsOverlay.Tests;

public class GlobalHotkeyServiceTests
{
    [Fact]
    public void AppSettings_GlobalPresetHotkeysEnabled_DefaultsToTrueAndClones()
    {
        var settings = new AppSettings();
        Assert.True(settings.GlobalPresetHotkeysEnabled);

        settings.GlobalPresetHotkeysEnabled = false;
        var clone = settings.Clone();
        Assert.False(clone.GlobalPresetHotkeysEnabled);
    }

    [Fact]
    public void GlobalHotkeyService_RegistersPresetsAndSupportsSuspendResume()
    {
        using var service = new GlobalHotkeyService();

        var overlayHk = new HotkeyBinding(0x7B, alt: true, ctrl: true, shift: true); // Ctrl+Alt+Shift+F12
        var stopHk = new HotkeyBinding(0x7A, alt: true, ctrl: true, shift: true);    // Ctrl+Alt+Shift+F11
        var presets = new List<PresetItem>
        {
            new() { Id = "t1", Title = "Тест 1", Text = "Тест один", Hotkey = new HotkeyBinding(0x79, alt: true, ctrl: true, shift: true) }
        };

        var (overlayOk, stopOk, err) = service.ApplyHotkeys(overlayHk, stopHk, presets, enablePresetHotkeys: true);
        Assert.True(overlayOk);
        Assert.True(stopOk);
        Assert.Null(err);

        service.SetSuspended(true);
        service.SetSuspended(false);
    }
}
