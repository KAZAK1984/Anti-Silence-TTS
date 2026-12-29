using GameTtsOverlay.Core.Autocomplete;
using GameTtsOverlay.Core.Configuration;
using GameTtsOverlay.Core.Normalization;
using GameTtsOverlay.Infrastructure.SpellCheck;
using Xunit;

namespace GameTtsOverlay.Tests;

public sealed class AutocompleteAndAcronymTests
{
    [Theory]
    [InlineData("пд2", "пэдэ два")]
    [InlineData("кс2", "каэс два")]
    [InlineData("дс", "дээс")]
    [InlineData("ммр", "эмэмэр")]
    [InlineData("фпс", "эфпээс")]
    [InlineData("бф4", "бээф четыре")]
    [InlineData("лвл", "левел")]
    [InlineData("хп", "хэпэ")]
    [InlineData("мб в дс пж", "эмбэ в дээс пэжэ")]
    [InlineData("тг и вк", "тэгэ и вэка")]
    [InlineData("pd2 и cs2", "пэдэ два и каэс два")]
    [InlineData("в мид с тобой к базе", "в мид с тобой к базе")]
    [InlineData("хм, тсс, брр", "хм, тсс, брр")]
    public void RussianTextNormalizer_ExpandsConsonantAcronymsAndGluedDigits_Safely(string input, string expected)
    {
        var actual = RussianTextNormalizer.Normalize(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RussianTextNormalizer_KeepDigitsMode_PreservesDigitsForMorphologyWorker()
    {
        var prepared = RussianTextNormalizer.Normalize("у нас есть 2 лопаты в пд2", convertNumbers: false);
        Assert.Equal("у нас есть 2 лопаты в пэдэ 2", prepared);
    }

    [Fact]
    public void UserVocabulary_PromotesWordsAfterSecondUse_AndUpdatesGhostT9AndSpellcheck()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"anti_silence_vocab_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var store = new JsonConfigStore(tempDir);
            var vocab = new UserVocabularyService(store);
            var autocomplete = new SmartAutocompleteService(vocab);

            Assert.True(autocomplete.BuiltInWordCount > 1000);

            // 1st use of a unique hero name -> NOT promoted yet (protects against one-off typos)
            vocab.RecordPhraseWords("забери квазимодник на миду");
            Assert.Equal(0, vocab.LearnedWordCount);
            Assert.Null(autocomplete.GetSuggestion("кваз", 4));

            // 2nd use -> promoted to top priority in Ghost-T9 and persisted to configs/user_vocab.json
            vocab.RecordPhraseWords("квазимодник пушит");
            Assert.Equal(1, vocab.LearnedWordCount);

            var sug = autocomplete.GetSuggestion("кваз", 4);
            Assert.NotNull(sug);
            Assert.Equal("квазимодник", sug.ReplacementWord);
            Assert.Equal("имодник", sug.GhostSuffix);

            // Case preservation ("Кваз" -> "Квазимодник", "КВАЗ" -> "КВАЗИМОДНИК")
            var titleSug = autocomplete.GetSuggestion("Кваз", 4);
            Assert.Equal("Квазимодник", titleSug?.ReplacementWord);
            Assert.Equal("имодник", titleSug?.GhostSuffix);

            var upperSug = autocomplete.GetSuggestion("КВАЗ", 4);
            Assert.Equal("КВАЗИМОДНИК", upperSug?.ReplacementWord);
            Assert.Equal("ИМОДНИК", upperSug?.GhostSuffix);

            // Built-in 'ё' completion and trailing space on accept
            var phrase = "давай ещ";
            var yoSug = autocomplete.GetSuggestion(phrase, phrase.Length);
            Assert.NotNull(yoSug);
            Assert.Equal("ещё", yoSug.ReplacementWord);
            Assert.Equal("ё", yoSug.GhostSuffix);

            var (appliedText, newCaret) = SmartAutocompleteService.ApplySuggestion(phrase, yoSug);
            Assert.Equal("давай ещё ", appliedText);
            Assert.Equal(appliedText.Length, newCaret);

            // Single-char prefix returns null (min prefix is 2)
            Assert.Null(autocomplete.GetSuggestion("п", 1));

            // Whitelist integration with BilingualSpellCheckService
            using var spell = new BilingualSpellCheckService();
            spell.UpdateLearnedWhitelist(vocab.GetLearnedWordsOrdered());
            var spans = spell.FindMisspelledSpans("квазимодник");
            Assert.Empty(spans);

            // Persistence across restart
            var reloaded = new UserVocabularyService(store);
            Assert.Contains("квазимодник", reloaded.GetLearnedWordsOrdered());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
