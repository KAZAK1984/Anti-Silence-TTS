using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GameTtsOverlay.Core.Autocomplete;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Input;
using GameTtsOverlay.Infrastructure.SpellCheck;
using GameTtsOverlay.Infrastructure.Tts;
using static GameTtsOverlay.App.UiLocalizationHelper;
using Brushes = System.Windows.Media.Brushes;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace GameTtsOverlay.App;

public partial class OverlayWindow : Window
{
    private sealed class HistoryRowViewModel
    {
        private static readonly SolidColorBrush SelectedBg = CreateFrozenBrush(59, 77, 166, 255, alpha: 68);
        private static readonly SolidColorBrush SelectedBorder = CreateFrozenBrush(96, 165, 250, alpha: 160);
        private static readonly SolidColorBrush FocusedBorder = CreateFrozenBrush(77, 166, 255, alpha: 95);
        private static readonly SolidColorBrush NormalBg = CreateFrozenBrush(0, 0, 0, alpha: 0);

        public required int Index { get; init; }
        public required string Text { get; init; }
        public required string RepeatBadgeText { get; init; }
        public required Visibility RepeatBadgeVisibility { get; init; }
        public required string OrderBadgeText { get; init; }
        public required Visibility OrderBadgeVisibility { get; init; }
        public required System.Windows.Media.Brush RowBackground { get; init; }
        public required System.Windows.Media.Brush RowBorderBrush { get; init; }

        public static HistoryRowViewModel Create(
            int index,
            PhraseHistoryItem item,
            bool isSelected,
            bool isFocused,
            int orderBadge)
        {
            return new HistoryRowViewModel
            {
                Index = index,
                Text = item.Text,
                RepeatBadgeText = item.RepeatBadgeText,
                RepeatBadgeVisibility = item.HasRepeatBadge ? Visibility.Visible : Visibility.Collapsed,
                OrderBadgeText = orderBadge > 0 ? $"#{orderBadge}" : string.Empty,
                OrderBadgeVisibility = orderBadge > 0 ? Visibility.Visible : Visibility.Collapsed,
                RowBackground = isSelected ? SelectedBg : NormalBg,
                RowBorderBrush = isSelected
                    ? SelectedBorder
                    : (isFocused ? FocusedBorder : Brushes.Transparent)
            };
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b, byte unused = 0, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    private static readonly SolidColorBrush ActiveColumnBg = CreateBrush(33, 43, 64);
    private static readonly SolidColorBrush ActiveColumnBorder = CreateBrush(77, 166, 255, 165);
    private static readonly SolidColorBrush ActiveHeaderBg = CreateBrush(43, 59, 89);
    private static readonly SolidColorBrush ActiveHeaderFg = CreateBrush(248, 250, 252);

    private static readonly SolidColorBrush InactiveColumnBg = CreateBrush(20, 25, 37);
    private static readonly SolidColorBrush InactiveColumnBorder = CreateBrush(39, 50, 70);
    private static readonly SolidColorBrush InactiveHeaderBg = CreateBrush(25, 33, 49);
    private static readonly SolidColorBrush InactiveHeaderFg = CreateBrush(130, 147, 173);

    private readonly WindowFocusService _focusService;
    private readonly Action<IReadOnlyList<string>, bool> _onSubmitPhrases;
    private readonly Action _onOpenSettings;
    private readonly Action<OverlayColumn>? _onActiveColumnChanged;
    private readonly SpellCheckUnderlineRenderer _spellCheckRenderer;
    private readonly SmartAutocompleteService _autocomplete;
    private readonly HistoryMultiSelectModel _historySelection = new();
    private readonly OverlayKeyboardHookService _keyboardHook = new();
    private readonly DispatcherTimer _caretBlinkTimer;

    private AppSettings _lastSettings = new();
    private SileroWorkerStatus _lastWorkerStatus = new(SileroWorkerState.Stopped, "unknown", null, string.Empty);
    private List<PresetItem> _allPresets = new();
    private List<PhraseHistoryItem> _allHistory = new();
    private List<PresetItem> _filteredPresets = new();
    private List<PhraseHistoryItem> _filteredHistory = new();

    private OverlayColumn _activeColumn = OverlayColumn.Presets;
    private AutocompleteSuggestion? _activeSuggestion;
    private bool _suppressDeactivateHide;
    private bool _hwndHookInstalled;
    private bool _isNoActivateSession;
    private int _virtualCaretIndex;
    private bool _virtualAllSelected;
    private bool _caretBlinkVisible = true;

    public OverlayWindow(
        WindowFocusService focusService,
        BilingualSpellCheckService spellCheckService,
        SmartAutocompleteService autocomplete,
        Action<IReadOnlyList<string>, bool> onSubmitPhrases,
        Action onOpenSettings,
        Action<OverlayColumn>? onActiveColumnChanged = null)
    {
        InitializeComponent();
        _focusService = focusService;
        _autocomplete = autocomplete;
        _onSubmitPhrases = onSubmitPhrases;
        _onOpenSettings = onOpenSettings;
        _onActiveColumnChanged = onActiveColumnChanged;
        _spellCheckRenderer = new SpellCheckUnderlineRenderer(InputTextBox, SpellCheckCanvas, spellCheckService);

        _keyboardHook.KeyDownIntercepted += ev => Dispatcher.BeginInvoke(() => HandleHookedKeyDown(ev));

        _caretBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _caretBlinkTimer.Tick += (_, _) =>
        {
            _caretBlinkVisible = !_caretBlinkVisible;
            UpdateVirtualCaretVisual();
        };

        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                _keyboardHook.Stop();
                _caretBlinkTimer.Stop();
            }
        };

        UpdateActiveColumnVisuals();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        EnsureWindowHooks();
    }

    protected override void OnClosed(EventArgs e)
    {
        _caretBlinkTimer.Stop();
        _keyboardHook.Dispose();
        base.OnClosed(e);
    }

    private void EnsureWindowHooks()
    {
        if (_hwndHookInstalled) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero) return;

        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProcHook);
        _hwndHookInstalled = true;
    }

    private nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_MOUSEACTIVATE && _isNoActivateSession)
        {
            handled = true;
            return new nint(Win32Interop.MA_NOACTIVATE);
        }

        return nint.Zero;
    }

    public void UpdateMetadata(
        AppSettings settings,
        IReadOnlyList<PresetItem> presets,
        IReadOnlyList<PhraseHistoryItem> history,
        SileroWorkerStatus workerStatus)
    {
        _lastSettings = settings.Clone();
        _lastWorkerStatus = workerStatus;
        _allPresets = presets.Select(p => p.Clone()).ToList();
        _allHistory = history.Select(h => h.Clone()).ToList();
        _activeColumn = settings.LastOverlayColumn;

        RefreshLocalizedLabels();
        RefreshFilteredLists(preserveSelection: false);
        UpdateActiveColumnVisuals();
    }

    public void UpdateHistory(IReadOnlyList<PhraseHistoryItem> history)
    {
        _allHistory = history.Select(h => h.Clone()).ToList();
        RefreshFilteredLists(preserveSelection: false);
    }

    public void RefreshLocalizedLabels()
    {
        var providerTag = _lastSettings.Provider switch
        {
            TtsProviderKind.SileroSidecar => $"Silero ({_lastSettings.Language}) • {_lastSettings.Speaker}",
            TtsProviderKind.PiperOnnx => $"Piper ({_lastSettings.Language}) • {FormatShortPiperSpeaker(_lastSettings.Speaker, _lastSettings.Language)}",
            TtsProviderKind.WindowsSapi => $"SAPI • {FormatShortSapiSpeaker(_lastSettings.Speaker)}",
            _ => _lastSettings.Provider.ToString()
        };

        var deviceTag = _lastSettings.Provider == TtsProviderKind.WindowsSapi
            ? "Windows"
            : _lastWorkerStatus.State switch
            {
                SileroWorkerState.Ready => _lastWorkerStatus.Device.ToUpperInvariant(),
                SileroWorkerState.Starting => L("Overlay.StateStarting"),
                SileroWorkerState.Restarting => L("Overlay.StateRestarting"),
                SileroWorkerState.Faulted => L("Overlay.StateError"),
                _ => L("Overlay.StateStopped")
            };

        StatusLabel.Text = $"{providerTag} • {deviceTag}";
        StatusDot.Fill = _lastSettings.Provider == TtsProviderKind.WindowsSapi
            ? CreateBrush(74, 222, 128)
            : _lastWorkerStatus.State switch
            {
                SileroWorkerState.Ready => CreateBrush(74, 222, 128),
                SileroWorkerState.Faulted => CreateBrush(248, 113, 113),
                _ => CreateBrush(250, 204, 21)
            };

        if (_lastSettings.PttEnabled)
        {
            PttBadge.Background = CreateBrush(30, 64, 48);
            PttBadgeText.Foreground = CreateBrush(134, 239, 172);
            PttBadgeText.Text = LF("Overlay.PttOn", HotkeyBinding.FormatVirtualKey(_lastSettings.PttVirtualKey));
        }
        else
        {
            PttBadge.Background = CreateBrush(40, 56, 77);
            PttBadgeText.Foreground = CreateBrush(165, 184, 208);
            PttBadgeText.Text = L("Overlay.PttOff");
        }

        PresetsList.Items.Refresh();
        RenderHistoryRows();
    }

    private static string FormatShortPiperSpeaker(string? speaker, string lang)
    {
        var voiceId = PiperVoiceCatalog.ResolvePiperVoiceId(speaker, lang);
        var parts = voiceId.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[1] : voiceId;
    }

    private static string FormatShortSapiSpeaker(string? speaker)
    {
        if (string.IsNullOrWhiteSpace(speaker)) return "default";
        return speaker
            .Replace("Microsoft ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" Desktop", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    public void ShowOverlay()
    {
        _suppressDeactivateHide = false;
        _isNoActivateSession = _lastSettings.OverlayNoActivateMode;
        _focusService.CaptureActiveGameWindow();

        InputTextBox.Text = string.Empty;
        _virtualCaretIndex = 0;
        _virtualAllSelected = false;
        _activeSuggestion = null;
        GhostSuggestionText.Visibility = Visibility.Collapsed;
        PresetsList.SelectedIndex = -1;
        _historySelection.Clear();
        RefreshFilteredLists(preserveSelection: false);
        UpdateActiveColumnVisuals();

        var workArea = SystemParameters.WorkArea;
        Left = Math.Round(workArea.Left + (workArea.Width - Width) / 2.0);
        Top = Math.Round(workArea.Top + Math.Max(40, workArea.Height * 0.16));

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        EnsureWindowHooks();
        Win32Interop.ApplyOverlayNoActivateStyle(hwnd, _isNoActivateSession);

        if (_isNoActivateSession)
        {
            ShowActivated = false;
            Show();
            Win32Interop.ShowWindowTopMostNoActivate(hwnd);
            _keyboardHook.Start(_lastSettings.StopSpeechHotkey);
            _caretBlinkVisible = true;
            _caretBlinkTimer.Start();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateVirtualCaretVisual);
        }
        else
        {
            _keyboardHook.Stop();
            _caretBlinkTimer.Stop();
            VirtualCaret.Visibility = Visibility.Collapsed;
            ShowActivated = true;
            Show();
            Activate();
            InputTextBox.Focus();
            Keyboard.Focus(InputTextBox);
        }

        _spellCheckRenderer.Refresh();
    }

    public void HideOverlay(bool restoreGameFocus = true)
    {
        _suppressDeactivateHide = true;
        _keyboardHook.Stop();
        _caretBlinkTimer.Stop();
        VirtualCaret.Visibility = Visibility.Collapsed;
        _activeSuggestion = null;
        GhostSuggestionText.Visibility = Visibility.Collapsed;

        var wasNoActivate = _isNoActivateSession;
        Hide();

        // In No-Activate mode the game never lost foreground activation; calling SetForegroundWindow isn't needed.
        if (restoreGameFocus && !wasNoActivate)
        {
            _focusService.RestoreGameWindowFocus();
        }
    }

    private void SetActiveColumn(OverlayColumn column, bool selectFirstIfNavigating = false)
    {
        var changed = _activeColumn != column;
        _activeColumn = column;

        if (column == OverlayColumn.Presets)
        {
            _historySelection.Clear();
            RenderHistoryRows();
            if (selectFirstIfNavigating && _filteredPresets.Count > 0 && PresetsList.SelectedIndex < 0)
            {
                PresetsList.SelectedIndex = 0;
                PresetsList.ScrollIntoView(PresetsList.SelectedItem);
            }
        }
        else
        {
            PresetsList.SelectedIndex = -1;
            if (selectFirstIfNavigating && _filteredHistory.Count > 0 && _historySelection.SelectedCount == 0)
            {
                _historySelection.SelectSingle(0, _filteredHistory.Count);
                RenderHistoryRows();
                ScrollHistoryIndexIntoView(0);
            }
        }

        UpdateActiveColumnVisuals();

        if (changed)
        {
            _lastSettings.LastOverlayColumn = column;
            _onActiveColumnChanged?.Invoke(column);
        }

        if (!_isNoActivateSession)
        {
            InputTextBox.Focus();
        }
    }

    private void UpdateActiveColumnVisuals()
    {
        var presetsActive = _activeColumn == OverlayColumn.Presets;

        PresetsColumnBorder.Background = presetsActive ? ActiveColumnBg : InactiveColumnBg;
        PresetsColumnBorder.BorderBrush = presetsActive ? ActiveColumnBorder : InactiveColumnBorder;
        PresetsColumnBorder.Opacity = presetsActive ? 1.0 : 0.78;
        PresetsHeaderBorder.Background = presetsActive ? ActiveHeaderBg : InactiveHeaderBg;
        PresetsHeaderText.Foreground = presetsActive ? ActiveHeaderFg : InactiveHeaderFg;

        HistoryColumnBorder.Background = !presetsActive ? ActiveColumnBg : InactiveColumnBg;
        HistoryColumnBorder.BorderBrush = !presetsActive ? ActiveColumnBorder : InactiveColumnBorder;
        HistoryColumnBorder.Opacity = !presetsActive ? 1.0 : 0.78;
        HistoryHeaderBorder.Background = !presetsActive ? ActiveHeaderBg : InactiveHeaderBg;
        HistoryHeaderText.Foreground = !presetsActive ? ActiveHeaderFg : InactiveHeaderFg;
    }

    private void OpenMenuButton_Click(object sender, RoutedEventArgs e)
    {
        HideOverlay(restoreGameFocus: false);
        _onOpenSettings();
    }

    private void RefreshFilteredLists(bool preserveSelection)
    {
        var query = InputTextBox.Text.Trim();

        _filteredPresets = string.IsNullOrEmpty(query)
            ? _allPresets
            : _allPresets
                .Where(p => p.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            p.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        PresetsList.ItemsSource = _filteredPresets;
        PresetsList.Visibility = _filteredPresets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PresetsEmptyText.Visibility = _filteredPresets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        _filteredHistory = string.IsNullOrEmpty(query)
            ? _allHistory
            : _allHistory
                .Where(h => h.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        if (!preserveSelection)
        {
            _historySelection.Clear();
        }

        HistoryScrollViewer.Visibility = _filteredHistory.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmptyText.Visibility = _filteredHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderHistoryRows();
    }

    private void RenderHistoryRows()
    {
        var rows = new List<HistoryRowViewModel>(_filteredHistory.Count);
        for (var i = 0; i < _filteredHistory.Count; i++)
        {
            var isSelected = _historySelection.IsSelected(i);
            var isFocused = _historySelection.FocusIndex == i;
            var orderBadge = _historySelection.GetPlaybackOrderBadge(i);
            rows.Add(HistoryRowViewModel.Create(i, _filteredHistory[i], isSelected, isFocused, orderBadge));
        }

        HistoryItemsControl.ItemsSource = rows;

        if (_historySelection.SelectedCount >= 2)
        {
            HistoryMultiBadge.Visibility = Visibility.Visible;
            HistoryMultiBadgeText.Text = LF("Overlay.HistoryQueueCount", _historySelection.SelectedCount);
        }
        else
        {
            HistoryMultiBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void ScrollHistoryIndexIntoView(int index)
    {
        if (index < 0 || index >= HistoryItemsControl.Items.Count) return;
        HistoryItemsControl.UpdateLayout();
        if (HistoryItemsControl.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
        {
            container.BringIntoView();
        }
    }

    private void InputTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isNoActivateSession) return;

        var pos = e.GetPosition(InputTextBox);
        var charIndex = InputTextBox.GetCharacterIndexFromPoint(pos, snapToText: true);
        if (charIndex >= 0)
        {
            _virtualCaretIndex = Math.Clamp(charIndex, 0, InputTextBox.Text.Length);
            _virtualAllSelected = false;
            ResetCaretBlink();
            RefreshGhostSuggestion();
        }
    }

    private void InputTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (!_isNoActivateSession)
        {
            RefreshGhostSuggestion();
        }
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(InputTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        _virtualCaretIndex = Math.Clamp(_virtualCaretIndex, 0, InputTextBox.Text.Length);
        PresetsList.SelectedIndex = -1;
        RefreshFilteredLists(preserveSelection: false);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_isNoActivateSession)
            {
                UpdateVirtualCaretVisual();
            }
            RefreshGhostSuggestion();
        });
    }

    private int GetCurrentCaretIndex() =>
        _isNoActivateSession
            ? Math.Clamp(_virtualCaretIndex, 0, InputTextBox.Text.Length)
            : Math.Clamp(InputTextBox.CaretIndex, 0, InputTextBox.Text.Length);

    private void RefreshGhostSuggestion()
    {
        if (!_lastSettings.AutocompleteEnabled || !IsVisible || _virtualAllSelected)
        {
            ClearGhostSuggestion();
            return;
        }

        if (!_isNoActivateSession && InputTextBox.SelectionLength > 0)
        {
            ClearGhostSuggestion();
            return;
        }

        var text = InputTextBox.Text;
        var caretIdx = GetCurrentCaretIndex();

        // Only render inline ghost suffix when nothing non-whitespace follows the caret, so it never overlaps text.
        if (caretIdx < text.Length && !string.IsNullOrWhiteSpace(text[caretIdx..]))
        {
            ClearGhostSuggestion();
            return;
        }

        var suggestion = _autocomplete.GetSuggestion(text, caretIdx);
        if (suggestion is null)
        {
            ClearGhostSuggestion();
            return;
        }

        _activeSuggestion = suggestion;
        GhostSuggestionText.Text = suggestion.GhostSuffix;

        var rect = InputTextBox.GetRectFromCharacterIndex(caretIdx, trailingEdge: false);
        if (rect.IsEmpty || double.IsNaN(rect.Left) || double.IsInfinity(rect.Left))
        {
            ClearGhostSuggestion();
            return;
        }

        Canvas.SetLeft(GhostSuggestionText, Math.Round(Math.Max(0, rect.Left)));
        Canvas.SetTop(GhostSuggestionText, Math.Round(Math.Max(0, rect.Top)));
        GhostSuggestionText.Visibility = Visibility.Visible;
    }

    private void ClearGhostSuggestion()
    {
        _activeSuggestion = null;
        GhostSuggestionText.Visibility = Visibility.Collapsed;
    }

    private void AcceptActiveSuggestion()
    {
        if (_activeSuggestion is null) return;

        var suggestion = _activeSuggestion;
        ClearGhostSuggestion();

        var (newText, newCaret) = SmartAutocompleteService.ApplySuggestion(InputTextBox.Text, suggestion);
        _virtualAllSelected = false;
        _virtualCaretIndex = newCaret;
        InputTextBox.Text = newText;
        InputTextBox.CaretIndex = newCaret;

        if (_isNoActivateSession)
        {
            ResetCaretBlink();
        }
        _spellCheckRenderer.Refresh();
    }

    private void SwitchColumnToggle()
    {
        var hadSelection = HasActiveListSelection;
        var targetCol = _activeColumn == OverlayColumn.Presets
            ? OverlayColumn.History
            : OverlayColumn.Presets;
        SetActiveColumn(targetCol, selectFirstIfNavigating: hadSelection);
    }

    private bool HasActiveListSelection =>
        _activeColumn == OverlayColumn.Presets
            ? PresetsList.SelectedIndex >= 0
            : _historySelection.SelectedCount > 0;

    // ================= No-Activate Hooked Keyboard Handling =================

    private void HandleHookedKeyDown(OverlayHookKeyEvent ev)
    {
        if (!IsVisible || !_isNoActivateSession) return;

        // Toggle overlay off if user presses the Overlay Hotkey again (e.g. Alt+T)
        if (_lastSettings.OverlayHotkey.Matches(ev.VirtualKey, ev.Alt, ev.Ctrl, ev.Shift, ev.Win))
        {
            HideOverlay();
            return;
        }

        if (ev.VirtualKey == 0x1B) // Escape
        {
            HideOverlay();
            return;
        }

        if (ev.VirtualKey == 0x0D) // Enter
        {
            SubmitCurrentSelectionOrInput();
            return;
        }

        // Autocomplete accept key (Tab by default): accepts ghost suggestion + trailing space,
        // or switches columns when no ghost suggestion is active.
        if (!ev.Alt && !ev.Ctrl && !ev.Shift && !ev.Win &&
            ev.VirtualKey == _lastSettings.AutocompleteAcceptVirtualKey)
        {
            if (_lastSettings.AutocompleteEnabled && _activeSuggestion is not null)
            {
                AcceptActiveSuggestion();
            }
            else
            {
                SwitchColumnToggle();
            }
            return;
        }

        // Direct preset hotkeys inside the overlay
        var matchedPreset = _allPresets.FirstOrDefault(p =>
            p.Hotkey is not null && p.Hotkey.Matches(ev.VirtualKey, ev.Alt, ev.Ctrl, ev.Shift, ev.Win));
        if (matchedPreset is not null)
        {
            HideOverlay();
            _onSubmitPhrases([matchedPreset.Text], false);
            return;
        }

        // Left / Right: switch column when input is empty or list has selection, or Alt+Left/Right; otherwise move caret
        if (ev.VirtualKey is 0x25 or 0x27)
        {
            var isLeft = ev.VirtualKey == 0x25;
            var canSwitchColumn = ev.Alt || (!ev.Ctrl && !ev.Shift && (string.IsNullOrEmpty(InputTextBox.Text) || HasActiveListSelection));
            if (canSwitchColumn)
            {
                var hadSelection = HasActiveListSelection;
                var targetCol = isLeft
                    ? (_activeColumn == OverlayColumn.History ? OverlayColumn.Presets : OverlayColumn.History)
                    : (_activeColumn == OverlayColumn.Presets ? OverlayColumn.History : OverlayColumn.Presets);
                SetActiveColumn(targetCol, selectFirstIfNavigating: hadSelection);
                return;
            }

            if (!ev.Alt)
            {
                _virtualAllSelected = false;
                _virtualCaretIndex = Math.Clamp(_virtualCaretIndex + (isLeft ? -1 : +1), 0, InputTextBox.Text.Length);
                ResetCaretBlink();
                RefreshGhostSuggestion();
            }
            return;
        }

        // Up / Down navigation in active column
        if (ev.VirtualKey is 0x26 or 0x28 && !ev.Alt && !ev.Ctrl)
        {
            NavigateActiveColumn(isDown: ev.VirtualKey == 0x28, shift: ev.Shift);
            return;
        }

        // Home / End
        if (ev.VirtualKey == 0x24 && !ev.Alt && !ev.Ctrl) // Home
        {
            _virtualAllSelected = false;
            _virtualCaretIndex = 0;
            ResetCaretBlink();
            RefreshGhostSuggestion();
            return;
        }

        if (ev.VirtualKey == 0x23 && !ev.Alt && !ev.Ctrl) // End
        {
            _virtualAllSelected = false;
            _virtualCaretIndex = InputTextBox.Text.Length;
            ResetCaretBlink();
            RefreshGhostSuggestion();
            return;
        }

        // Ctrl shortcuts: Select All / Copy / Cut / Paste / Delete Word
        if (ev.Ctrl && !ev.Alt && !ev.Win)
        {
            switch (ev.VirtualKey)
            {
                case 0x41: // Ctrl+A
                    _virtualAllSelected = InputTextBox.Text.Length > 0;
                    _virtualCaretIndex = InputTextBox.Text.Length;
                    ResetCaretBlink();
                    return;

                case 0x43: // Ctrl+C
                    if (!string.IsNullOrEmpty(InputTextBox.Text))
                    {
                        try { Clipboard.SetText(InputTextBox.Text); } catch { }
                    }
                    return;

                case 0x58: // Ctrl+X
                    if (!string.IsNullOrEmpty(InputTextBox.Text))
                    {
                        try { Clipboard.SetText(InputTextBox.Text); } catch { }
                        InputTextBox.Text = string.Empty;
                        _virtualCaretIndex = 0;
                        _virtualAllSelected = false;
                        ResetCaretBlink();
                    }
                    return;

                case 0x56: // Ctrl+V
                    try
                    {
                        if (Clipboard.ContainsText())
                        {
                            var clip = Clipboard.GetText().Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                            if (!string.IsNullOrEmpty(clip))
                            {
                                InsertTextAtVirtualCaret(clip);
                            }
                        }
                    }
                    catch
                    {
                    }
                    return;

                case 0x08: // Ctrl+Backspace (delete previous word)
                    DeletePreviousWordAtVirtualCaret();
                    return;
            }
        }

        if (ev.VirtualKey == 0x08) // Backspace
        {
            DeleteBackwardAtVirtualCaret();
            return;
        }

        if (ev.VirtualKey == 0x2E) // Delete
        {
            DeleteForwardAtVirtualCaret();
            return;
        }

        if (!string.IsNullOrEmpty(ev.Text))
        {
            InsertTextAtVirtualCaret(ev.Text);
        }
    }

    private void InsertTextAtVirtualCaret(string insertion)
    {
        var current = InputTextBox.Text;
        if (_virtualAllSelected)
        {
            InputTextBox.Text = insertion;
            _virtualCaretIndex = insertion.Length;
            _virtualAllSelected = false;
        }
        else
        {
            var idx = Math.Clamp(_virtualCaretIndex, 0, current.Length);
            InputTextBox.Text = current.Insert(idx, insertion);
            _virtualCaretIndex = idx + insertion.Length;
        }

        InputTextBox.CaretIndex = _virtualCaretIndex;
        ResetCaretBlink();
    }

    private void DeleteBackwardAtVirtualCaret()
    {
        var current = InputTextBox.Text;
        if (current.Length == 0) return;

        if (_virtualAllSelected)
        {
            InputTextBox.Text = string.Empty;
            _virtualCaretIndex = 0;
            _virtualAllSelected = false;
            ResetCaretBlink();
            return;
        }

        var idx = Math.Clamp(_virtualCaretIndex, 0, current.Length);
        if (idx <= 0) return;

        InputTextBox.Text = current.Remove(idx - 1, 1);
        _virtualCaretIndex = idx - 1;
        InputTextBox.CaretIndex = _virtualCaretIndex;
        ResetCaretBlink();
    }

    private void DeletePreviousWordAtVirtualCaret()
    {
        var current = InputTextBox.Text;
        if (current.Length == 0) return;

        if (_virtualAllSelected)
        {
            InputTextBox.Text = string.Empty;
            _virtualCaretIndex = 0;
            _virtualAllSelected = false;
            ResetCaretBlink();
            return;
        }

        var idx = Math.Clamp(_virtualCaretIndex, 0, current.Length);
        if (idx <= 0) return;

        var start = idx;
        while (start > 0 && char.IsWhiteSpace(current[start - 1])) start--;
        while (start > 0 && !char.IsWhiteSpace(current[start - 1])) start--;

        InputTextBox.Text = current.Remove(start, idx - start);
        _virtualCaretIndex = start;
        InputTextBox.CaretIndex = _virtualCaretIndex;
        ResetCaretBlink();
    }

    private void DeleteForwardAtVirtualCaret()
    {
        var current = InputTextBox.Text;
        if (current.Length == 0) return;

        if (_virtualAllSelected)
        {
            InputTextBox.Text = string.Empty;
            _virtualCaretIndex = 0;
            _virtualAllSelected = false;
            ResetCaretBlink();
            return;
        }

        var idx = Math.Clamp(_virtualCaretIndex, 0, current.Length);
        if (idx >= current.Length) return;

        InputTextBox.Text = current.Remove(idx, 1);
        InputTextBox.CaretIndex = _virtualCaretIndex;
        ResetCaretBlink();
    }

    private void ResetCaretBlink()
    {
        _caretBlinkVisible = true;
        _caretBlinkTimer.Stop();
        if (_isNoActivateSession && IsVisible)
        {
            _caretBlinkTimer.Start();
        }
        UpdateVirtualCaretVisual();
    }

    private void UpdateVirtualCaretVisual()
    {
        if (!_isNoActivateSession || !IsVisible || !_caretBlinkVisible || InputTextBox.IsKeyboardFocused)
        {
            VirtualCaret.Visibility = Visibility.Collapsed;
            return;
        }

        var idx = Math.Clamp(_virtualCaretIndex, 0, InputTextBox.Text.Length);
        var rect = InputTextBox.GetRectFromCharacterIndex(idx, trailingEdge: false);
        if (rect.IsEmpty || double.IsNaN(rect.Left) || double.IsInfinity(rect.Left))
        {
            Canvas.SetLeft(VirtualCaret, 1);
            Canvas.SetTop(VirtualCaret, 2);
        }
        else
        {
            Canvas.SetLeft(VirtualCaret, Math.Round(Math.Max(0, rect.Left)));
            Canvas.SetTop(VirtualCaret, Math.Round(Math.Max(0, rect.Top)));
            if (rect.Height > 6 && !double.IsInfinity(rect.Height))
            {
                VirtualCaret.Height = Math.Round(rect.Height);
            }
        }

        VirtualCaret.Visibility = Visibility.Visible;
    }

    // ================= Classic Mode (Focused) Keyboard Handling =================

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // In No-Activate mode, all keys are already processed by OverlayKeyboardHookService.
        if (_isNoActivateSession) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var alt = (mods & ModifierKeys.Alt) != 0;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        var win = (mods & ModifierKeys.Windows) != 0;

        if (key == Key.Escape)
        {
            e.Handled = true;
            HideOverlay();
            return;
        }

        if (key == Key.Enter)
        {
            e.Handled = true;
            SubmitCurrentSelectionOrInput();
            return;
        }

        var vkEarly = KeyInterop.VirtualKeyFromKey(key);
        if (!alt && !ctrl && !shift && !win && vkEarly == _lastSettings.AutocompleteAcceptVirtualKey)
        {
            e.Handled = true;
            if (_lastSettings.AutocompleteEnabled && _activeSuggestion is not null)
            {
                AcceptActiveSuggestion();
            }
            else
            {
                SwitchColumnToggle();
            }
            return;
        }

        if (key is Key.Left or Key.Right)
        {
            var canSwitchColumn = alt || (!ctrl && !shift && (string.IsNullOrEmpty(InputTextBox.Text) || HasActiveListSelection));
            if (canSwitchColumn)
            {
                e.Handled = true;
                var hadSelection = HasActiveListSelection;
                var targetCol = key == Key.Left
                    ? (_activeColumn == OverlayColumn.History ? OverlayColumn.Presets : OverlayColumn.History)
                    : (_activeColumn == OverlayColumn.Presets ? OverlayColumn.History : OverlayColumn.Presets);
                SetActiveColumn(targetCol, selectFirstIfNavigating: hadSelection);
                return;
            }
        }

        if (key is Key.Down or Key.Up && !alt && !ctrl)
        {
            e.Handled = true;
            NavigateActiveColumn(isDown: key == Key.Down, shift: shift);
            return;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        var matchedPreset = _allPresets.FirstOrDefault(p =>
            p.Hotkey is not null && p.Hotkey.Matches(vk, alt, ctrl, shift, win));

        if (matchedPreset is not null)
        {
            e.Handled = true;
            HideOverlay();
            _onSubmitPhrases([matchedPreset.Text], false);
        }
    }

    private void NavigateActiveColumn(bool isDown, bool shift)
    {
        if (_activeColumn == OverlayColumn.Presets)
        {
            if (_filteredPresets.Count == 0) return;

            if (isDown)
            {
                var next = PresetsList.SelectedIndex + 1;
                if (next < _filteredPresets.Count)
                {
                    PresetsList.SelectedIndex = next;
                    PresetsList.ScrollIntoView(PresetsList.SelectedItem);
                }
            }
            else
            {
                if (PresetsList.SelectedIndex > 0)
                {
                    PresetsList.SelectedIndex--;
                    PresetsList.ScrollIntoView(PresetsList.SelectedItem);
                }
                else
                {
                    PresetsList.SelectedIndex = -1;
                }
            }
            return;
        }

        if (_filteredHistory.Count > 0)
        {
            var delta = isDown ? +1 : -1;
            _historySelection.MoveKeyboard(delta, _filteredHistory.Count, extendWithShift: shift);
            RenderHistoryRows();
            if (_historySelection.FocusIndex >= 0)
            {
                ScrollHistoryIndexIntoView(_historySelection.FocusIndex);
            }
        }
    }

    private void SubmitCurrentSelectionOrInput()
    {
        if (_activeColumn == OverlayColumn.Presets && PresetsList.SelectedItem is PresetItem selectedPreset)
        {
            HideOverlay();
            _onSubmitPhrases([selectedPreset.Text], false);
            return;
        }

        if (_activeColumn == OverlayColumn.History && _historySelection.SelectedCount > 0)
        {
            var orderedPhrases = _historySelection.OrderedIndices
                .Where(idx => idx >= 0 && idx < _filteredHistory.Count)
                .Select(idx => _filteredHistory[idx].Text)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            HideOverlay();
            if (orderedPhrases.Count > 0)
            {
                _onSubmitPhrases(orderedPhrases, true);
            }
            return;
        }

        var typed = InputTextBox.Text.Trim();
        HideOverlay();
        if (!string.IsNullOrWhiteSpace(typed))
        {
            _onSubmitPhrases([typed], true);
        }
    }

    private void PresetsColumn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_activeColumn != OverlayColumn.Presets)
        {
            SetActiveColumn(OverlayColumn.Presets);
        }
    }

    private void HistoryColumn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_activeColumn != OverlayColumn.History)
        {
            SetActiveColumn(OverlayColumn.History);
        }
    }

    private void HistoryRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int rowIndex } ||
            rowIndex < 0 || rowIndex >= _filteredHistory.Count)
        {
            return;
        }

        e.Handled = true;
        if (_activeColumn != OverlayColumn.History)
        {
            SetActiveColumn(OverlayColumn.History);
        }

        var mods = Keyboard.Modifiers;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;

        if (e.ClickCount == 2 && !ctrl && !shift)
        {
            var text = _filteredHistory[rowIndex].Text;
            HideOverlay();
            _onSubmitPhrases([text], true);
            return;
        }

        if (shift)
        {
            _historySelection.SelectRange(rowIndex, _filteredHistory.Count, keepExistingCtrlItems: ctrl);
        }
        else if (ctrl)
        {
            _historySelection.ToggleCtrl(rowIndex, _filteredHistory.Count);
        }
        else
        {
            _historySelection.SelectSingle(rowIndex, _filteredHistory.Count);
        }

        RenderHistoryRows();
        if (!_isNoActivateSession)
        {
            InputTextBox.Focus();
        }
    }

    private void PresetsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PresetsList.SelectedItem is not PresetItem selected)
        {
            return;
        }

        HideOverlay();
        _onSubmitPhrases([selected.Text], false);
    }

    private void PresetsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isNoActivateSession)
        {
            InputTextBox.Focus();
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_suppressDeactivateHide && !_isNoActivateSession && IsVisible)
        {
            HideOverlay(restoreGameFocus: false);
        }
    }

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b, byte alpha = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
        brush.Freeze();
        return brush;
    }
}
