namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Explorer-style multi-selection state machine (Click, Ctrl+Click, Shift+Click, Up/Down, Shift+Up/Down)
/// that preserves the exact user selection order for sequential TTS playback.
/// </summary>
public sealed class HistoryMultiSelectModel
{
    private readonly List<int> _orderedIndices = new();

    public int AnchorIndex { get; private set; } = -1;
    public int FocusIndex { get; private set; } = -1;

    public IReadOnlyList<int> OrderedIndices => _orderedIndices;
    public int SelectedCount => _orderedIndices.Count;

    public bool IsSelected(int index) => _orderedIndices.Contains(index);

    /// <summary>
    /// Returns 1-based playback queue position when 2 or more items are selected; otherwise 0.
    /// </summary>
    public int GetPlaybackOrderBadge(int index)
    {
        if (_orderedIndices.Count < 2) return 0;
        var pos = _orderedIndices.IndexOf(index);
        return pos >= 0 ? pos + 1 : 0;
    }

    public void Clear()
    {
        _orderedIndices.Clear();
        AnchorIndex = -1;
        FocusIndex = -1;
    }

    public void SelectSingle(int index, int totalCount)
    {
        _orderedIndices.Clear();
        if (index >= 0 && index < totalCount)
        {
            _orderedIndices.Add(index);
            AnchorIndex = index;
            FocusIndex = index;
        }
        else
        {
            AnchorIndex = -1;
            FocusIndex = -1;
        }
    }

    public void ToggleCtrl(int index, int totalCount)
    {
        if (index < 0 || index >= totalCount) return;

        var existingPos = _orderedIndices.IndexOf(index);
        if (existingPos >= 0)
        {
            _orderedIndices.RemoveAt(existingPos);
        }
        else
        {
            _orderedIndices.Add(index);
        }

        AnchorIndex = index;
        FocusIndex = index;
    }

    public void SelectRange(int targetIndex, int totalCount, bool keepExistingCtrlItems = false)
    {
        if (targetIndex < 0 || targetIndex >= totalCount) return;

        var anchor = AnchorIndex >= 0 && AnchorIndex < totalCount ? AnchorIndex : 0;
        AnchorIndex = anchor;
        FocusIndex = targetIndex;

        var range = BuildDirectionalRange(anchor, targetIndex);

        if (!keepExistingCtrlItems)
        {
            _orderedIndices.Clear();
            _orderedIndices.AddRange(range);
        }
        else
        {
            foreach (var idx in range)
            {
                if (!_orderedIndices.Contains(idx))
                {
                    _orderedIndices.Add(idx);
                }
            }
        }
    }

    public void MoveKeyboard(int delta, int totalCount, bool extendWithShift)
    {
        if (totalCount <= 0 || delta == 0) return;

        if (!extendWithShift)
        {
            if (FocusIndex < 0)
            {
                if (delta > 0)
                {
                    SelectSingle(0, totalCount);
                }
                else
                {
                    Clear();
                }
                return;
            }

            var next = FocusIndex + delta;
            if (next < 0)
            {
                Clear();
            }
            else
            {
                SelectSingle(Math.Min(totalCount - 1, next), totalCount);
            }
        }
        else
        {
            if (FocusIndex < 0)
            {
                if (delta > 0)
                {
                    SelectSingle(0, totalCount);
                }
                return;
            }

            var next = Math.Clamp(FocusIndex + delta, 0, totalCount - 1);
            SelectRange(next, totalCount, keepExistingCtrlItems: false);
        }
    }

    private static List<int> BuildDirectionalRange(int from, int to)
    {
        var count = Math.Abs(to - from) + 1;
        var list = new List<int>(count);
        var step = from <= to ? 1 : -1;
        for (var i = from; ; i += step)
        {
            list.Add(i);
            if (i == to) break;
        }
        return list;
    }
}
