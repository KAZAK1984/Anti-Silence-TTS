using System.Runtime.InteropServices;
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
}
