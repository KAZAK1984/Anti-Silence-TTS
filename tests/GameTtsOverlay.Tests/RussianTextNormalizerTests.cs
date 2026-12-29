using GameTtsOverlay.Core.Normalization;
using Xunit;

namespace GameTtsOverlay.Tests;

public class RussianTextNormalizerTests
{
    [Theory]
    [InlineData(0, "ноль")]
    [InlineData(2, "два")]
    [InlineData(5, "пять")]
    [InlineData(15, "пятнадцать")]
    [InlineData(21, "двадцать один")]
    [InlineData(105, "сто пять")]
    [InlineData(1000, "одна тысяча")]
    [InlineData(2000, "две тысячи")]
    [InlineData(5000, "пять тысяч")]
    [InlineData(-15, "минус пятнадцать")]
    public void NumberToWords_ConvertsIntegersCorrectly(long input, string expected)
    {
        Assert.Equal(expected, RussianTextNormalizer.NumberToWords(input));
    }

    [Fact]
    public void Normalize_ConvertsGamingAnglicismsAndNumbers()
    {
        var result = RussianTextNormalizer.Normalize("2 на mid, push! gg wp");
        Assert.Equal("два на мид, пуш! гэгэ вэпэ", result);
    }

    [Fact]
    public void Normalize_ConvertsDecimalsAndSymbols()
    {
        var result = RussianTextNormalizer.Normalize("урон +2.5, хп 100%");
        Assert.Equal("урон плюс два и пять, хэпэ сто процент", result);
    }

    [Fact]
    public void Normalize_TransliteratesUnknownLatinAndStripsUnsupportedSymbols()
    {
        var result = RussianTextNormalizer.Normalize("Чекни discord #12!!!");
        Assert.Equal("Чекни дискорд двенадцать!", result);
    }

    [Fact]
    public void Normalize_EmptyOrWhitespace_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, RussianTextNormalizer.Normalize("   "));
    }
}
