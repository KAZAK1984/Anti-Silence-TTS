using GameTtsOverlay.Core.Localization;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.SpellCheck;
using Xunit;

namespace GameTtsOverlay.Tests;

public class LocalizationAndSpellCheckTests
{
    [Fact]
    public void LocalizationFiles_RuAndEn_LoadCleanlyAndHaveMatchingKeys()
    {
        var repoRoot = FindRepoRoot();
        var localesDir = Path.Combine(repoRoot, "src", "GameTtsOverlay.App", "Locales");

        var ruSvc = new LocalizationService(localesDir);
        ruSvc.SetLanguage("ru");
        var ruMap = ruSvc.GetAllStrings();

        var enSvc = new LocalizationService(localesDir);
        enSvc.SetLanguage("en");
        var enMap = enSvc.GetAllStrings();

        Assert.NotEmpty(ruMap);
        Assert.Equal(ruMap.Keys.OrderBy(k => k), enMap.Keys.OrderBy(k => k));
        Assert.Equal("⚙ Меню", ruSvc.Get("Overlay.MenuButton"));
        Assert.Equal("⚙ Menu", enSvc.Get("Overlay.MenuButton"));
        Assert.Equal("Не назначено", ruSvc.Get("Common.Unassigned"));
        Assert.Equal("Unassigned", enSvc.Get("Common.Unassigned"));
    }

    [Fact]
    public void PresetItem_CreateDefaults_RespectsSelectedLanguage()
    {
        var ru = PresetItem.CreateDefaults("ru");
        var en = PresetItem.CreateDefaults("en");

        Assert.Equal(9, ru.Count);
        Assert.Equal(9, en.Count);
        Assert.Equal("Враг на миду", ru[0].Text);
        Assert.Equal("Enemy on mid", en[0].Text);
        Assert.Equal("GG WP", en[8].Text);
    }

    [Fact]
    public void BilingualSpellCheck_AcceptsValidRuEnAndGamingWords_AndFlagsTyposOnly()
    {
        using var checker = new BilingualSpellCheckService();

        var validInput = "Привет враг на миду push mid hello world gg";
        var validSpans = checker.FindMisspelledSpans(validInput);
        Assert.Empty(validSpans);

        // Mixed-script word "привet" is always flagged regardless of OS dictionaries.
        var mixedInput = "привет привet";
        var mixedSpans = checker.FindMisspelledSpans(mixedInput);
        Assert.Contains(mixedSpans, s => mixedInput.Substring(s.Start, s.Length) == "привet");

        if (checker.IsRussianAvailable && checker.IsEnglishAvailable)
        {
            const string typoText = "превет hello wrld";
            var spans = checker.FindMisspelledSpans(typoText);
            var flaggedWords = spans.Select(s => typoText.Substring(s.Start, s.Length)).ToList();

            Assert.Contains("превет", flaggedWords);
            Assert.Contains("wrld", flaggedWords);
            Assert.DoesNotContain("hello", flaggedWords);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Anti-Silence.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Anti-Silence.slnx");
    }
}
