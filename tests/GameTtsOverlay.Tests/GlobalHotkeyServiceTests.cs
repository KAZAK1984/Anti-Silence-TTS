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
    public void AppSettings_OverlayNoActivateMode_DefaultsToTrueAndClones()
    {
        var settings = new AppSettings();
        Assert.True(settings.OverlayNoActivateMode);

        settings.OverlayNoActivateMode = false;
        var clone = settings.Clone();
        Assert.False(clone.OverlayNoActivateMode);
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

    [Fact]
    public void GlobalHotkeyService_SkipsUnmodifiedPresetMatchingPttKey_ButAllowsInsertPttWithNumZeroPreset()
    {
        using var service = new GlobalHotkeyService();

        var overlayHk = new HotkeyBinding(0x7B, alt: true, ctrl: true, shift: true);
        var stopHk = new HotkeyBinding(0x7A, alt: true, ctrl: true, shift: true);

        // Case 1: PTT = Num 0 (0x60) and Preset = Num 0 (0x60) -> conflict detected & skipped
        var sameKeyPresets = new List<PresetItem>
        {
            new() { Id = "p10", Title = "Повтор", Text = "Повтор", Hotkey = new HotkeyBinding(0x60) }
        };
        var (_, _, conflictErr) = service.ApplyHotkeys(
            overlayHk,
            stopHk,
            sameKeyPresets,
            enablePresetHotkeys: true,
            reservedPttVirtualKey: 0x60);
        Assert.NotNull(conflictErr);

        // Case 2: PTT = Insert (0x2D) and Preset = F24 (0x87, unmodified) -> distinct keys, no conflict
        var distinctPresets = new List<PresetItem>
        {
            new() { Id = "p10", Title = "Ок", Text = "Ок", Hotkey = new HotkeyBinding(0x87) }
        };
        var (ovOk, stOk, distinctErr) = service.ApplyHotkeys(
            overlayHk,
            stopHk,
            distinctPresets,
            enablePresetHotkeys: true,
            reservedPttVirtualKey: 0x2D);
        Assert.True(ovOk);
        Assert.True(stOk);
        Assert.Null(distinctErr);
    }
}
