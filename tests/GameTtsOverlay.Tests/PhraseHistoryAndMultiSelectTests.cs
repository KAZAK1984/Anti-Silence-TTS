using GameTtsOverlay.Core.Configuration;
using GameTtsOverlay.Core.Models;
using Xunit;

namespace GameTtsOverlay.Tests;

public sealed class PhraseHistoryAndMultiSelectTests
{
    [Fact]
    public void PhraseHistory_DeduplicatesWithStreakFromX2_SortsByRecencyIgnoringHighStreak_AndCapsAtTen()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"anti_silence_hist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var store = new JsonConfigStore(tempDir);
            var service = new PhraseHistoryService(store, maxItems: 10);

            // 1st time spoken -> no x badge
            service.RecordPhrase("Первая реплика");
            var s1 = service.GetSnapshot();
            Assert.Single(s1);
            Assert.Equal(1, s1[0].Count);
            Assert.False(s1[0].HasRepeatBadge);
            Assert.Equal(string.Empty, s1[0].RepeatBadgeText);

            // Build up a x19 streak on "Первая реплика"
            for (var i = 0; i < 18; i++)
            {
                service.RecordPhrase("первая реплика");
            }

            var s19 = service.GetSnapshot();
            Assert.Single(s19);
            Assert.Equal(19, s19[0].Count);
            Assert.True(s19[0].HasRepeatBadge);
            Assert.Equal("x19", s19[0].RepeatBadgeText);

            // Speak a brand new phrase once -> must sit ABOVE the x19 phrase (strict recency!)
            service.RecordPhrase("Свежая фраза");
            var sAfterNew = service.GetSnapshot();
            Assert.Equal(2, sAfterNew.Count);
            Assert.Equal("Свежая фраза", sAfterNew[0].Text);
            Assert.False(sAfterNew[0].HasRepeatBadge);
            Assert.Equal("первая реплика", sAfterNew[1].Text);
            Assert.Equal("x19", sAfterNew[1].RepeatBadgeText);

            // Push 9 more unique phrases so total exceeds 10 -> x19 drops out as the 11th oldest!
            for (var i = 1; i <= 9; i++)
            {
                service.RecordPhrase($"Фраза номер {i}");
            }

            var capped = service.GetSnapshot();
            Assert.Equal(10, capped.Count);
            Assert.Equal("Фраза номер 9", capped[0].Text);
            Assert.Equal("Свежая фраза", capped[9].Text);
            Assert.DoesNotContain(capped, x => x.Text.Equals("первая реплика", StringComparison.OrdinalIgnoreCase));

            // Reload from disk (configs/history.json) and verify persistence + LastOverlayColumn
            var settings = store.LoadSettings();
            settings.LastOverlayColumn = OverlayColumn.History;
            store.SaveSettings(settings);
            Assert.Equal(OverlayColumn.History, store.LoadSettings().LastOverlayColumn);

            var reloaded = new PhraseHistoryService(store).GetSnapshot();
            Assert.Equal(10, reloaded.Count);
            Assert.Equal("Фраза номер 9", reloaded[0].Text);

            service.Clear();
            Assert.Empty(new PhraseHistoryService(store).GetSnapshot());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void HistoryMultiSelectModel_PreservesExactCtrlAndDirectionalShiftOrder()
    {
        var sel = new HistoryMultiSelectModel();

        // Ctrl-selection in custom order: #4 -> #1 -> #7
        sel.SelectSingle(4, totalCount: 10);
        Assert.Equal([4], sel.OrderedIndices);
        Assert.Equal(0, sel.GetPlaybackOrderBadge(4)); // Single selection hides queue badge

        sel.ToggleCtrl(1, totalCount: 10);
        sel.ToggleCtrl(7, totalCount: 10);
        Assert.Equal([4, 1, 7], sel.OrderedIndices);
        Assert.Equal(1, sel.GetPlaybackOrderBadge(4));
        Assert.Equal(2, sel.GetPlaybackOrderBadge(1));
        Assert.Equal(3, sel.GetPlaybackOrderBadge(7));

        // Ctrl-toggle off #1 -> remaining order is #4 -> #7
        sel.ToggleCtrl(1, totalCount: 10);
        Assert.Equal([4, 7], sel.OrderedIndices);
        Assert.Equal(1, sel.GetPlaybackOrderBadge(4));
        Assert.Equal(2, sel.GetPlaybackOrderBadge(7));

        // Explorer Shift-range downward (#2 -> Shift+#5) => [2, 3, 4, 5]
        sel.SelectSingle(2, totalCount: 10);
        sel.SelectRange(5, totalCount: 10);
        Assert.Equal([2, 3, 4, 5], sel.OrderedIndices);

        // Adjusting Shift target upward from same anchor #2 (#2 -> Shift+#0) => [2, 1, 0]
        sel.SelectRange(0, totalCount: 10);
        Assert.Equal([2, 1, 0], sel.OrderedIndices);

        // Keyboard Shift+Down from #3 => [3, 4, 5]
        sel.SelectSingle(3, totalCount: 10);
        sel.MoveKeyboard(+1, totalCount: 10, extendWithShift: true);
        sel.MoveKeyboard(+1, totalCount: 10, extendWithShift: true);
        Assert.Equal([3, 4, 5], sel.OrderedIndices);
    }
}
