using System.Runtime.InteropServices;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Input;
using Xunit;

namespace GameTtsOverlay.Tests;

public class InputStructSizeTests
{
    [Fact]
    public void Win32InputStruct_MatchesNativeSizeForSendInput()
    {
        var expectedSize = Environment.Is64BitProcess ? 40 : 28;
        Assert.Equal(expectedSize, Marshal.SizeOf<Win32Interop.INPUT>());
    }

    [Fact]
    public void PttController_DistinguishesInsertExtendedScanCode_FromNumpadZero()
    {
        // VK_INSERT (0x2D) and VK_NUMPAD0 (0x60) both map to scan code 0x52,
        // so Insert MUST carry KEYEVENTF_EXTENDEDKEY while Numpad0 MUST NOT.
        Assert.True(PttController.TryBuildInputPacket(0x2D, keyUp: false, out var insertDown));
        Assert.Equal(Win32Interop.INPUT_KEYBOARD, insertDown.type);
        Assert.Equal(0x52, insertDown.U.ki.wScan);
        Assert.NotEqual(0u, insertDown.U.ki.dwFlags & Win32Interop.KEYEVENTF_EXTENDEDKEY);

        Assert.True(PttController.TryBuildInputPacket(0x60, keyUp: false, out var num0Down));
        Assert.Equal(Win32Interop.INPUT_KEYBOARD, num0Down.type);
        Assert.Equal(0x52, num0Down.U.ki.wScan);
        Assert.Equal(0u, num0Down.U.ki.dwFlags & Win32Interop.KEYEVENTF_EXTENDEDKEY);
    }

    [Theory]
    [InlineData(0x21)] // PageUp
    [InlineData(0x22)] // PageDown
    [InlineData(0x23)] // End
    [InlineData(0x24)] // Home
    [InlineData(0x25)] // Left
    [InlineData(0x26)] // Up
    [InlineData(0x27)] // Right
    [InlineData(0x28)] // Down
    [InlineData(0x2C)] // PrintScreen
    [InlineData(0x2D)] // Insert
    [InlineData(0x2E)] // Delete
    [InlineData(0x6F)] // Numpad Divide
    [InlineData(0xA3)] // RCtrl
    [InlineData(0xA5)] // RAlt
    public void PttController_SetsExtendedKeyFlag_ForAllNavigationAndExtendedKeys(int vk)
    {
        Assert.True(PttController.TryBuildInputPacket(vk, keyUp: false, out var packet));
        Assert.NotEqual(0u, packet.U.ki.dwFlags & Win32Interop.KEYEVENTF_EXTENDEDKEY);
    }

    [Fact]
    public void PttController_BuildsMouseInputPacket_ForSideButtons()
    {
        Assert.True(PttController.TryBuildInputPacket(HotkeyBinding.VkXButton1, keyUp: false, out var m4Down));
        Assert.Equal(Win32Interop.INPUT_MOUSE, m4Down.type);
        Assert.Equal(Win32Interop.MOUSEEVENTF_XDOWN, m4Down.U.mi.dwFlags);
        Assert.Equal(Win32Interop.XBUTTON1, m4Down.U.mi.mouseData);
        Assert.Equal(Win32Interop.PttInjectedExtraInfo, m4Down.U.mi.dwExtraInfo);
    }
}
