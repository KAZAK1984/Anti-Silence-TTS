using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Input;
using GameTtsOverlay.Infrastructure.SpellCheck;
using GameTtsOverlay.Infrastructure.Tts;
using static GameTtsOverlay.App.UiLocalizationHelper;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace GameTtsOverlay.App;

public partial class OverlayWindow : Window
{
    private readonly WindowFocusService _focusService;
    private readonly Action<string> _onSubmitPhrase;
    private readonly Action _onOpenSettings;
    private readonly SpellCheckUnderlineRenderer _spellCheckRenderer;

    private AppSettings _lastSettings = new();
    private SileroWorkerStatus _lastWorkerStatus = new(SileroWorkerState.Stopped, "unknown", null, string.Empty);
    private List<PresetItem> _allPresets = new();
    private bool _suppressDeactivateHide;

    public OverlayWindow(
        WindowFocusService focusService,
        BilingualSpellCheckService spellCheckService,
        Action<string> onSubmitPhrase,
        Action onOpenSettings)
    {
        InitializeComponent();
        _focusService = focusService;
        _onSubmitPhrase = onSubmitPhrase;
        _onOpenSettings = onOpenSettings;
        _spellCheckRenderer = new SpellCheckUnderlineRenderer(InputTextBox, SpellCheckCanvas, spellCheckService);
    }

    public void UpdateMetadata(AppSettings settings, IReadOnlyList<PresetItem> presets, SileroWorkerStatus workerStatus)
    {
        _lastSettings = settings.Clone();
        _lastWorkerStatus = workerStatus;
        _allPresets = presets.Select(p => p.Clone()).ToList();

        RefreshLocalizedLabels();
        RefreshFilteredPresets();
    }

    public void RefreshLocalizedLabels()
    {
        var providerTag = _lastSettings.Provider == TtsProviderKind.SileroSidecar
            ? $"Silero ({_lastSettings.Language}) • {_lastSettings.Speaker}"
            : _lastSettings.Provider.ToString();

        var deviceTag = _lastWorkerStatus.State switch
        {
            SileroWorkerState.Ready => _lastWorkerStatus.Device.ToUpperInvariant(),
            SileroWorkerState.Starting => L("Overlay.StateStarting"),
            SileroWorkerState.Restarting => L("Overlay.StateRestarting"),
            SileroWorkerState.Faulted => L("Overlay.StateError"),
            _ => L("Overlay.StateStopped")
        };

        StatusLabel.Text = $"{providerTag} • {deviceTag}";
        StatusDot.Fill = _lastWorkerStatus.State switch
        {
            SileroWorkerState.Ready => new SolidColorBrush(System.Windows.Media.Color.FromRgb(74, 222, 128)),
            SileroWorkerState.Faulted => new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113)),
            _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21))
        };

        if (_lastSettings.PttEnabled)
        {
            PttBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 64, 48));
            PttBadgeText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(134, 239, 172));
            PttBadgeText.Text = LF("Overlay.PttOn", HotkeyBinding.FormatVirtualKey(_lastSettings.PttVirtualKey));
        }
        else
        {
            PttBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 56, 77));
            PttBadgeText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 184, 208));
            PttBadgeText.Text = L("Overlay.PttOff");
        }

        PresetsList.Items.Refresh();
    }

    public void ShowOverlay()
    {
        _suppressDeactivateHide = false;
        _focusService.CaptureActiveGameWindow();

        InputTextBox.Text = string.Empty;
        RefreshFilteredPresets();
        PresetsList.SelectedIndex = -1;

        var workArea = SystemParameters.WorkArea;
        Left = Math.Round(workArea.Left + (workArea.Width - Width) / 2.0);
        Top = Math.Round(workArea.Top + Math.Max(40, workArea.Height * 0.18));

        Show();
        Activate();
        InputTextBox.Focus();
        Keyboard.Focus(InputTextBox);
        _spellCheckRenderer.Refresh();
    }

    private void OpenMenuButton_Click(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateHide = true;
        Hide();
        _onOpenSettings();
    }

    private void RefreshFilteredPresets()
    {
        var query = InputTextBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _allPresets
            : _allPresets
                .Where(p => p.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            p.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        PresetsList.ItemsSource = filtered;
        PresetsList.Visibility = filtered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(InputTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        RefreshFilteredPresets();
        PresetsList.SelectedIndex = -1;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            e.Handled = true;
            HideAndRestoreGameFocus();
            return;
        }

        if (key == Key.Enter)
        {
            e.Handled = true;
            string? phrase = null;
            if (PresetsList.SelectedItem is PresetItem selected)
            {
                phrase = selected.Text;
            }
            else if (!string.IsNullOrWhiteSpace(InputTextBox.Text))
            {
                phrase = InputTextBox.Text.Trim();
            }

            HideAndRestoreGameFocus();
            if (!string.IsNullOrWhiteSpace(phrase))
            {
                _onSubmitPhrase(phrase);
            }
            return;
        }

        if (key == Key.Down && PresetsList.Items.Count > 0)
        {
            e.Handled = true;
            var next = PresetsList.SelectedIndex + 1;
            if (next < PresetsList.Items.Count)
            {
                PresetsList.SelectedIndex = next;
                PresetsList.ScrollIntoView(PresetsList.SelectedItem);
            }
            return;
        }

        if (key == Key.Up && PresetsList.Items.Count > 0)
        {
            e.Handled = true;
            if (PresetsList.SelectedIndex > 0)
            {
                PresetsList.SelectedIndex--;
                PresetsList.ScrollIntoView(PresetsList.SelectedItem);
            }
            else
            {
                PresetsList.SelectedIndex = -1;
            }
            return;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        var mods = Keyboard.Modifiers;
        var alt = (mods & ModifierKeys.Alt) != 0;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        var win = (mods & ModifierKeys.Windows) != 0;

        var matchedPreset = _allPresets.FirstOrDefault(p =>
            p.Hotkey is not null && p.Hotkey.Matches(vk, alt, ctrl, shift, win));

        if (matchedPreset is not null)
        {
            e.Handled = true;
            HideAndRestoreGameFocus();
            _onSubmitPhrase(matchedPreset.Text);
        }
    }

    private void PresetsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PresetsList.SelectedItem is not PresetItem selected)
        {
            return;
        }

        HideAndRestoreGameFocus();
        _onSubmitPhrase(selected.Text);
    }

    private void PresetsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        InputTextBox.Focus();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_suppressDeactivateHide && IsVisible)
        {
            Hide();
        }
    }

    private void HideAndRestoreGameFocus()
    {
        _suppressDeactivateHide = true;
        _focusService.RestoreGameWindowFocus();
        Hide();
    }
}
