using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Core.Configuration;
using GameTtsOverlay.Core.Localization;
using GameTtsOverlay.Core.Logging;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Audio;
using GameTtsOverlay.Infrastructure.Input;
using GameTtsOverlay.Infrastructure.Services;
using GameTtsOverlay.Infrastructure.SpellCheck;
using GameTtsOverlay.Infrastructure.Tts;
using static GameTtsOverlay.App.UiLocalizationHelper;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using Point = System.Windows.Point;

namespace GameTtsOverlay.App;

public partial class SettingsWindow : Window
{
    private enum CaptureTarget
    {
        None,
        OverlayHotkey,
        StopHotkey,
        PttKey,
        AutocompleteKey,
        PresetHotkey
    }

    private sealed record ProviderOption(TtsProviderKind Kind, string Label);
    private sealed record SpeakerOption(string Id, string Label);
    private sealed record UiLangOption(string Code, string Label);
    private sealed record DeviceOption(string? Id, string Label);
    private sealed record HelpEntry(int TabIndex, string TabNameKey, FrameworkElement Target, string TitleKey, string BodyKey);

    private static readonly string[] RussianSpeakers =
    [
        "aidar",
        "eugene",
        "baya",
        "kseniya",
        "xenia",
        "aidar_bass",
        "eugene_fast",
        "robot",
        "xenia_fast",
        "baya_soft"
    ];
    private static readonly string[] EnglishSpeakers =
    [
        "en_0", "en_1", "en_2", "en_3", "en_4", "en_5",
        "en_10", "en_18", "en_21", "en_33", "en_45", "en_56", "en_72", "en_99"
    ];

    private readonly AudioMixerService _audioMixer;
    private readonly SileroProcessManager _processManager;
    private readonly PiperProcessManager _piperProcessManager;
    private readonly TtsModelManager _modelManager;
    private readonly SpeechCoordinatorService _speechCoordinator;
    private readonly JsonConfigStore _configStore;
    private readonly IAppLogger _logger;
    private readonly TtsLruCache _cache;
    private readonly StatsTrackerService _statsTracker;
    private readonly PhraseHistoryService _historyService;
    private readonly RuntimeEnvironmentInfo _runtimeEnv;
    private readonly Action<AppSettings, List<PresetItem>> _onSave;
    private readonly Action<string> _onTestSpeech;
    private readonly Action _onFullFactoryReset;
    private readonly Action<string>? _onUiLanguageChanged;
    private readonly Action<bool>? _onCaptureStateChanged;
    private readonly SpellCheckUnderlineRenderer _presetSpellCheckRenderer;

    private readonly List<HelpEntry> _helpEntries = new();
    private AppSettings _workingSettings;
    private ObservableCollection<PresetItem> _workingPresets;
    private CaptureTarget _captureTarget = CaptureTarget.None;
    private bool _updatingPresetFields;
    private bool _suppressUiLangEvent;
    private bool _suppressVoiceSelectionEvents;
    private bool _isBusyModelOperation;
    private bool _helpOpen;
    private int _currentHelpIndex;

    public SettingsWindow(
        AppSettings currentSettings,
        IReadOnlyList<PresetItem> currentPresets,
        AudioMixerService audioMixer,
        SileroProcessManager processManager,
        PiperProcessManager piperProcessManager,
        TtsModelManager modelManager,
        SpeechCoordinatorService speechCoordinator,
        BilingualSpellCheckService spellCheckService,
        JsonConfigStore configStore,
        IAppLogger logger,
        TtsLruCache cache,
        StatsTrackerService statsTracker,
        PhraseHistoryService historyService,
        RuntimeEnvironmentInfo runtimeEnv,
        Action<AppSettings, List<PresetItem>> onSave,
        Action<string> onTestSpeech,
        Action onFullFactoryReset,
        Action<string>? onUiLanguageChanged = null,
        Action<bool>? onCaptureStateChanged = null)
    {
        InitializeComponent();
        _audioMixer = audioMixer;
        _processManager = processManager;
        _piperProcessManager = piperProcessManager;
        _modelManager = modelManager;
        _speechCoordinator = speechCoordinator;
        _configStore = configStore;
        _logger = logger;
        _cache = cache;
        _statsTracker = statsTracker;
        _historyService = historyService;
        _runtimeEnv = runtimeEnv;
        _onSave = onSave;
        _onTestSpeech = onTestSpeech;
        _onFullFactoryReset = onFullFactoryReset;
        _onUiLanguageChanged = onUiLanguageChanged;
        _onCaptureStateChanged = onCaptureStateChanged;

        _presetSpellCheckRenderer = new SpellCheckUnderlineRenderer(PresetTextBox, PresetSpellCheckCanvas, spellCheckService);

        _workingSettings = currentSettings.Clone();
        _workingPresets = new ObservableCollection<PresetItem>(currentPresets.Select(p => p.Clone()));

        BuildHelpEntries();
        PopulateStaticControls();
        LoadFromSettings(_workingSettings);
        RefreshAudioDevices();
        RefreshModelAssetUi();
        UpdatePlayPresetButton(_speechCoordinator.IsSpeaking);
        RefreshStatsAndSystemInfo();

        _processManager.StatusChanged += OnSileroWorkerStatusChanged;
        _piperProcessManager.StatusChanged += OnPiperWorkerStatusChanged;
        _audioMixer.DevicesChanged += OnAudioDevicesChanged;
        _speechCoordinator.SpeakingStateChanged += OnSpeakingStateChanged;
        _statsTracker.StatsChanged += OnStatsChanged;
    }

    public bool IsCapturingHotkey => _captureTarget != CaptureTarget.None;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyDarkTitleBar(hwnd);
    }

    private void SetCaptureTarget(CaptureTarget target)
    {
        _captureTarget = target;
        _onCaptureStateChanged?.Invoke(IsCapturingHotkey);
    }

    private void BuildHelpEntries()
    {
        _helpEntries.AddRange(
        [
            // Tab 0: Voice & TTS
            new HelpEntry(0, "Settings.Tab.Voice", ProviderSection, "Help.Provider.Title", "Help.Provider.Body"),
            new HelpEntry(0, "Settings.Tab.Voice", LanguageSection, "Help.Language.Title", "Help.Language.Body"),
            new HelpEntry(0, "Settings.Tab.Voice", SpeakerSection, "Help.Speaker.Title", "Help.Speaker.Body"),
            new HelpEntry(0, "Settings.Tab.Voice", SampleRateSection, "Help.SampleRate.Title", "Help.SampleRate.Body"),
            new HelpEntry(0, "Settings.Tab.Voice", NormalizeTextCheck, "Help.Normalize.Title", "Help.Normalize.Body"),
            new HelpEntry(0, "Settings.Tab.Voice", WorkerStatusBorder, "Help.Worker.Title", "Help.Worker.Body"),

            // Tab 1: Audio & VB-CABLE
            new HelpEntry(1, "Settings.Tab.Audio", VbCableBanner, "Help.VbBanner.Title", "Help.VbBanner.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", MicDeviceSection, "Help.MicDevice.Title", "Help.MicDevice.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", CableDeviceSection, "Help.CableDevice.Title", "Help.CableDevice.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", MonitorDeviceSection, "Help.MonitorDevice.Title", "Help.MonitorDevice.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", MicPassthroughCheck, "Help.MicPassthrough.Title", "Help.MicPassthrough.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", SelfMonitorCheck, "Help.SelfMonitor.Title", "Help.SelfMonitor.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", VolumeSlidersSection, "Help.Volumes.Title", "Help.Volumes.Body"),
            new HelpEntry(1, "Settings.Tab.Audio", LatencySection, "Help.Latency.Title", "Help.Latency.Body"),

            // Tab 2: PTT & Hotkeys
            new HelpEntry(2, "Settings.Tab.Hotkeys", OverlayHotkeyRow, "Help.OverlayHotkey.Title", "Help.OverlayHotkey.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", StopHotkeyRow, "Help.StopHotkey.Title", "Help.StopHotkey.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", GlobalPresetHotkeysCheck, "Help.GlobalPresets.Title", "Help.GlobalPresets.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", OverlayNoActivateCheck, "Help.OverlayNoActivate.Title", "Help.OverlayNoActivate.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", AutocompleteKeyRow, "Help.Autocomplete.Title", "Help.Autocomplete.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", PttEnabledCheck, "Help.PttEnabled.Title", "Help.PttEnabled.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", PttKeyRow, "Help.PttKey.Title", "Help.PttKey.Body"),
            new HelpEntry(2, "Settings.Tab.Hotkeys", PttDelaysSection, "Help.PttDelays.Title", "Help.PttDelays.Body"),

            // Tab 3: Presets
            new HelpEntry(3, "Settings.Tab.Presets", PresetsEditorList, "Help.PresetsList.Title", "Help.PresetsList.Body"),
            new HelpEntry(3, "Settings.Tab.Presets", PresetEditBorder, "Help.PresetEditor.Title", "Help.PresetEditor.Body"),

            // Tab 4: Stats, System Info & Reset
            new HelpEntry(4, "Settings.Tab.System", StatsCardBorder, "Help.StatsCard.Title", "Help.StatsCard.Body"),
            new HelpEntry(4, "Settings.Tab.System", SystemInfoBorder, "Help.SystemCard.Title", "Help.SystemCard.Body"),
            new HelpEntry(4, "Settings.Tab.System", ResetSectionBorder, "Help.ResetCard.Title", "Help.ResetCard.Body")
        ]);
    }

    private void PopulateStaticControls()
    {
        _suppressUiLangEvent = true;
        UiLanguageCombo.ItemsSource = new[]
        {
            new UiLangOption("ru", "RU"),
            new UiLangOption("en", "EN")
        };
        UiLanguageCombo.DisplayMemberPath = nameof(UiLangOption.Label);
        UiLanguageCombo.SelectedValuePath = nameof(UiLangOption.Code);
        UiLanguageCombo.SelectedValue = LocalizationService.NormalizeCode(_workingSettings.UiLanguage);
        _suppressUiLangEvent = false;

        RefreshProviderOptions(_workingSettings.Provider);

        LanguageCombo.ItemsSource = new[] { "ru", "en" };
        SampleRateCombo.ItemsSource = new[] { 48000, 24000 };
    }

    private void RefreshProviderOptions(TtsProviderKind selectedKind)
    {
        ProviderCombo.ItemsSource = new[]
        {
            new ProviderOption(TtsProviderKind.SileroSidecar, L("Settings.ProviderSilero")),
            new ProviderOption(TtsProviderKind.WindowsSapi, L("Settings.ProviderSapi")),
            new ProviderOption(TtsProviderKind.PiperOnnx, L("Settings.ProviderPiper"))
        };
        ProviderCombo.DisplayMemberPath = nameof(ProviderOption.Label);
        ProviderCombo.SelectedValuePath = nameof(ProviderOption.Kind);
        ProviderCombo.SelectedValue = selectedKind;
    }

    private void LoadFromSettings(AppSettings settings)
    {
        _suppressVoiceSelectionEvents = true;
        try
        {
            ProviderCombo.SelectedValue = settings.Provider;
            UpdateProviderInfo(settings.Provider);
            LanguageCombo.SelectedItem = settings.Language is "en" ? "en" : "ru";
            PopulateSpeakersForProviderAndLanguage(settings.Provider, (string)LanguageCombo.SelectedItem, settings.Speaker);
            SampleRateCombo.SelectedItem = settings.SampleRate is 24000 ? 24000 : 48000;
            NormalizeTextCheck.IsChecked = settings.NormalizeText;
        }
        finally
        {
            _suppressVoiceSelectionEvents = false;
        }

        RefreshModelAssetUi();

        MicPassthroughCheck.IsChecked = settings.MicPassthroughEnabled;
        SelfMonitorCheck.IsChecked = settings.SelfMonitorEnabled;
        MicVolumeSlider.Value = settings.MicVolume;
        TtsVolumeSlider.Value = settings.TtsCableVolume;
        MonitorVolumeSlider.Value = settings.SelfMonitorVolume;
        UpdateVolumeLabels();
        LatencyBox.Text = settings.WasapiLatencyMs.ToString(CultureInfo.InvariantCulture);

        GlobalPresetHotkeysCheck.IsChecked = settings.GlobalPresetHotkeysEnabled;
        OverlayNoActivateCheck.IsChecked = settings.OverlayNoActivateMode;
        AutocompleteEnabledCheck.IsChecked = settings.AutocompleteEnabled;
        PttEnabledCheck.IsChecked = settings.PttEnabled;
        PttPreDelayBox.Text = settings.PttPreDelayMs.ToString(CultureInfo.InvariantCulture);
        PttPostDelayBox.Text = settings.PttPostDelayMs.ToString(CultureInfo.InvariantCulture);

        var isAutoStartRegistered = StartupManagerService.IsRegistered();
        StartWithWindowsCheck.IsChecked = isAutoStartRegistered;
        _workingSettings.StartWithWindows = isAutoStartRegistered;

        RefreshHotkeyButtonLabels();

        PresetsEditorList.ItemsSource = _workingPresets;
        if (_workingPresets.Count > 0)
        {
            PresetsEditorList.SelectedIndex = 0;
        }
    }

    private void UiLanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiLangEvent) return;
        if (UiLanguageCombo.SelectedValue is not string langCode) return;

        var normalized = LocalizationService.NormalizeCode(langCode);
        _workingSettings.UiLanguage = normalized;

        var currentProvider = GetSelectedProvider();
        var currentLang = GetSelectedLanguage();
        var currentSpeaker = GetSelectedSpeakerId(currentProvider, currentLang);
        _workingSettings.PhysicalMicDeviceId = MicDeviceCombo.SelectedValue as string;
        _workingSettings.VirtualCableDeviceId = CableDeviceCombo.SelectedValue as string;
        _workingSettings.MonitorDeviceId = MonitorDeviceCombo.SelectedValue as string;

        _onUiLanguageChanged?.Invoke(normalized);

        _suppressVoiceSelectionEvents = true;
        try
        {
            RefreshProviderOptions(currentProvider);
            UpdateProviderInfo(currentProvider);
            PopulateSpeakersForProviderAndLanguage(currentProvider, currentLang, currentSpeaker);
        }
        finally
        {
            _suppressVoiceSelectionEvents = false;
        }

        RefreshModelAssetUi();
        UpdatePlayPresetButton(_speechCoordinator.IsSpeaking);
        RefreshAudioDevices();
        RefreshHotkeyButtonLabels();
        RefreshStatsAndSystemInfo();
        PresetsEditorList.Items.Refresh();

        if (_helpOpen)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RenderActiveHelpOverlay);
        }
    }

    private void RefreshAudioDevices()
    {
        var capture = _audioMixer.GetCaptureDevices();
        var render = _audioMixer.GetRenderDevices();
        var defaultTag = L("Settings.DeviceDefaultTag");

        var micOptions = new List<DeviceOption> { new(null, L("Settings.MicAuto")) };
        micOptions.AddRange(capture.Select(d => new DeviceOption(d.Id, d.IsDefault ? $"{d.FriendlyName} {defaultTag}" : d.FriendlyName)));

        MicDeviceCombo.ItemsSource = micOptions;
        MicDeviceCombo.DisplayMemberPath = nameof(DeviceOption.Label);
        MicDeviceCombo.SelectedValuePath = nameof(DeviceOption.Id);
        MicDeviceCombo.SelectedValue = _workingSettings.PhysicalMicDeviceId;
        if (MicDeviceCombo.SelectedIndex < 0) MicDeviceCombo.SelectedIndex = 0;

        var cableOptions = new List<DeviceOption> { new(null, L("Settings.CableAuto")) };
        cableOptions.AddRange(render.Select(d => new DeviceOption(d.Id, d.IsVirtualCable ? $"{d.FriendlyName} [VB-CABLE]" : d.FriendlyName)));

        CableDeviceCombo.ItemsSource = cableOptions;
        CableDeviceCombo.DisplayMemberPath = nameof(DeviceOption.Label);
        CableDeviceCombo.SelectedValuePath = nameof(DeviceOption.Id);
        CableDeviceCombo.SelectedValue = _workingSettings.VirtualCableDeviceId;
        if (CableDeviceCombo.SelectedIndex < 0) CableDeviceCombo.SelectedIndex = 0;

        var monitorOptions = new List<DeviceOption> { new(null, L("Settings.MonitorAuto")) };
        monitorOptions.AddRange(render.Select(d => new DeviceOption(d.Id, d.IsDefault ? $"{d.FriendlyName} {defaultTag}" : d.FriendlyName)));

        MonitorDeviceCombo.ItemsSource = monitorOptions;
        MonitorDeviceCombo.DisplayMemberPath = nameof(DeviceOption.Label);
        MonitorDeviceCombo.SelectedValuePath = nameof(DeviceOption.Id);
        MonitorDeviceCombo.SelectedValue = _workingSettings.MonitorDeviceId;
        if (MonitorDeviceCombo.SelectedIndex < 0) MonitorDeviceCombo.SelectedIndex = 0;

        var cableDetected = render.Any(d => d.IsVirtualCable);
        if (cableDetected)
        {
            VbCableDownloadLinkBlock.Visibility = Visibility.Collapsed;
            var (isCableDefaultMic, defaultMicName) = _audioMixer.GetWindowsDefaultCaptureStatus();
            if (isCableDefaultMic)
            {
                VbCableBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(74, 222, 128));
                VbCableStatusText.Text = LF("Settings.VbActiveStatus", _audioMixer.ActiveCableName, _audioMixer.ActiveMicName);
            }
            else
            {
                VbCableBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                VbCableStatusText.Text = LF(
                    "Settings.VbNotDefaultMicStatus",
                    _audioMixer.ActiveCableName,
                    string.IsNullOrWhiteSpace(defaultMicName) ? "?" : defaultMicName);
            }
        }
        else
        {
            VbCableBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            VbCableStatusText.Text = L("Settings.VbMissingStatus");
            VbCableDownloadLinkBlock.Visibility = Visibility.Visible;
        }
    }

    private TtsProviderKind GetSelectedProvider() =>
        ProviderCombo.SelectedValue is TtsProviderKind kind ? kind : _workingSettings.Provider;

    private string GetSelectedLanguage() =>
        LanguageCombo.SelectedItem is string lang && lang == "en" ? "en" : "ru";

    private string GetSelectedSpeakerId(TtsProviderKind provider, string lang)
    {
        if (SpeakerCombo.SelectedValue is string val && !string.IsNullOrWhiteSpace(val))
        {
            return val.Trim();
        }

        if (SpeakerCombo.SelectedItem is SpeakerOption opt)
        {
            return opt.Id;
        }

        if (SpeakerCombo.SelectedItem is string str && !string.IsNullOrWhiteSpace(str))
        {
            return str.Trim();
        }

        if (provider == TtsProviderKind.SileroSidecar && !string.IsNullOrWhiteSpace(SpeakerCombo.Text))
        {
            return SpeakerCombo.Text.Trim();
        }

        return provider switch
        {
            TtsProviderKind.PiperOnnx => PiperVoiceCatalog.GetDefaultVoice(lang),
            TtsProviderKind.WindowsSapi => SapiTtsProvider.GetInstalledVoices(lang).FirstOrDefault()?.Name ?? "default",
            _ => lang == "en" ? "en_0" : "aidar"
        };
    }

    private void PopulateSpeakersForProviderAndLanguage(TtsProviderKind provider, string lang, string? currentSpeaker = null)
    {
        SpeakerCombo.ItemsSource = null;

        if (provider == TtsProviderKind.SileroSidecar)
        {
            SpeakerCombo.DisplayMemberPath = string.Empty;
            SpeakerCombo.SelectedValuePath = string.Empty;
            SpeakerCombo.IsEditable = true;
            var list = lang == "en" ? EnglishSpeakers : RussianSpeakers;
            SpeakerCombo.ItemsSource = list;

            if (!string.IsNullOrWhiteSpace(currentSpeaker) && list.Contains(currentSpeaker))
            {
                SpeakerCombo.SelectedItem = currentSpeaker;
                SpeakerCombo.Text = currentSpeaker;
            }
            else if (!string.IsNullOrWhiteSpace(currentSpeaker) && !currentSpeaker.Contains('-', StringComparison.Ordinal) && !currentSpeaker.Contains(' ', StringComparison.Ordinal))
            {
                SpeakerCombo.Text = currentSpeaker;
            }
            else
            {
                SpeakerCombo.SelectedIndex = 0;
            }
            return;
        }

        if (provider == TtsProviderKind.PiperOnnx)
        {
            SpeakerCombo.IsEditable = false;
            var downloaded = _modelManager.GetDownloadedPiperVoiceIds(_workingSettings.CustomWorkerScriptPath);
            var voices = PiperVoiceCatalog.GetVoicesForLanguage(lang);
            var options = voices.Select(v =>
            {
                var badge = downloaded.Contains(v.VoiceId)
                    ? "[✓]"
                    : $"(~{v.EstimatedMb} MB)";
                return new SpeakerOption(v.VoiceId, $"{v.DisplayName} {badge}");
            }).ToList();

            SpeakerCombo.DisplayMemberPath = nameof(SpeakerOption.Label);
            SpeakerCombo.SelectedValuePath = nameof(SpeakerOption.Id);
            SpeakerCombo.ItemsSource = options;

            var targetId = PiperVoiceCatalog.ResolvePiperVoiceId(currentSpeaker, lang);
            if (options.Any(o => string.Equals(o.Id, targetId, StringComparison.OrdinalIgnoreCase)))
            {
                SpeakerCombo.SelectedValue = targetId;
            }
            else if (options.Count > 0)
            {
                SpeakerCombo.SelectedIndex = 0;
            }
            return;
        }

        // Windows SAPI
        SpeakerCombo.IsEditable = false;
        var sapiVoices = SapiTtsProvider.GetInstalledVoices(lang);
        var sapiOptions = sapiVoices.Count > 0
            ? sapiVoices.Select(v => new SpeakerOption(v.Name, $"{v.Name} ({v.Culture})")).ToList()
            : [new SpeakerOption("default", L("Settings.Model.NoSapiVoices"))];

        SpeakerCombo.DisplayMemberPath = nameof(SpeakerOption.Label);
        SpeakerCombo.SelectedValuePath = nameof(SpeakerOption.Id);
        SpeakerCombo.ItemsSource = sapiOptions;

        if (!string.IsNullOrWhiteSpace(currentSpeaker) &&
            sapiOptions.Any(o => string.Equals(o.Id, currentSpeaker, StringComparison.OrdinalIgnoreCase)))
        {
            SpeakerCombo.SelectedValue = currentSpeaker;
        }
        else if (sapiOptions.Count > 0)
        {
            SpeakerCombo.SelectedIndex = 0;
        }
    }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressVoiceSelectionEvents) return;
        if (ProviderCombo.SelectedValue is not TtsProviderKind kind) return;

        UpdateProviderInfo(kind);
        var lang = GetSelectedLanguage();

        _suppressVoiceSelectionEvents = true;
        try
        {
            PopulateSpeakersForProviderAndLanguage(kind, lang);
        }
        finally
        {
            _suppressVoiceSelectionEvents = false;
        }

        RefreshModelAssetUi();
    }

    private void UpdateProviderInfo(TtsProviderKind kind)
    {
        var prefix = kind switch
        {
            TtsProviderKind.WindowsSapi => "Settings.ProviderInfo.Sapi",
            TtsProviderKind.PiperOnnx => "Settings.ProviderInfo.Piper",
            _ => "Settings.ProviderInfo.Silero"
        };

        ProviderQualityText.Text = L($"{prefix}.Quality");
        ProviderSpeedText.Text = L($"{prefix}.Speed");
        ProviderResourcesText.Text = L($"{prefix}.Resources");
        ProviderSummaryText.Text = L($"{prefix}.Summary");
        SampleRateCombo.IsEnabled = kind != TtsProviderKind.PiperOnnx;
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressVoiceSelectionEvents) return;
        if (LanguageCombo.SelectedItem is not string lang) return;

        var provider = GetSelectedProvider();
        _suppressVoiceSelectionEvents = true;
        try
        {
            PopulateSpeakersForProviderAndLanguage(provider, lang);
        }
        finally
        {
            _suppressVoiceSelectionEvents = false;
        }

        RefreshModelAssetUi();
    }

    private void SpeakerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressVoiceSelectionEvents) return;
        RefreshModelAssetUi();
    }

    private void RefreshModelAssetUi()
    {
        if (ModelAssetStatusText is null || WorkerStatusText is null) return;

        var provider = GetSelectedProvider();
        var lang = GetSelectedLanguage();
        var speaker = GetSelectedSpeakerId(provider, lang);
        var asset = _modelManager.GetAssetStatus(
            provider,
            lang,
            speaker,
            _workingSettings.CustomPythonPath,
            _workingSettings.CustomWorkerScriptPath);

        if (!_isBusyModelOperation)
        {
            WorkerStatusText.Text = provider switch
            {
                TtsProviderKind.WindowsSapi => L("Worker.Status.SapiReady"),
                TtsProviderKind.PiperOnnx => FormatEngineStatus(TtsProviderKind.PiperOnnx, _piperProcessManager.CurrentStatus),
                _ => FormatEngineStatus(TtsProviderKind.SileroSidecar, _processManager.CurrentStatus)
            };
        }

        if (provider == TtsProviderKind.WindowsSapi)
        {
            ModelAssetStatusText.Foreground = asset.IsReadyToUse
                ? new SolidColorBrush(Color.FromRgb(74, 222, 128))
                : new SolidColorBrush(Color.FromRgb(252, 211, 77));
            ModelAssetStatusText.Text = asset.IsReadyToUse
                ? LF("Settings.Model.SapiBuiltin", asset.InstalledModelsCountForProvider)
                : L("Settings.Model.NoSapiVoices");

            RestartWorkerButton.Visibility = Visibility.Collapsed;
            DownloadModelButton.Visibility = Visibility.Collapsed;
            DeleteModelButton.Visibility = Visibility.Collapsed;
            TestVoiceButton.IsEnabled = !_isBusyModelOperation && asset.IsReadyToUse;
            return;
        }

        RestartWorkerButton.Visibility = Visibility.Visible;
        RestartWorkerButton.IsEnabled = !_isBusyModelOperation && asset.IsReadyToUse;
        TestVoiceButton.IsEnabled = !_isBusyModelOperation;

        if (asset.IsReadyToUse)
        {
            var fileName = !string.IsNullOrWhiteSpace(asset.ModelFilePath)
                ? System.IO.Path.GetFileName(asset.ModelFilePath)
                : speaker;
            var mb = asset.InstalledModelBytes / (1024.0 * 1024.0);
            ModelAssetStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            ModelAssetStatusText.Text = LF("Settings.Model.InstalledFormat", fileName, mb);
            DownloadModelButton.Visibility = Visibility.Collapsed;
            DeleteModelButton.Visibility = Visibility.Visible;
            DeleteModelButton.IsEnabled = !_isBusyModelOperation;
        }
        else if (asset.IsModelDownloaded && !asset.IsPackageInstalled)
        {
            ModelAssetStatusText.Foreground = new SolidColorBrush(Color.FromRgb(252, 211, 77));
            ModelAssetStatusText.Text = LF("Settings.Model.PackageMissingFormat", asset.EstimatedDownloadMb);
            DownloadModelButton.Visibility = Visibility.Visible;
            DownloadModelButton.IsEnabled = !_isBusyModelOperation;
            DeleteModelButton.Visibility = Visibility.Visible;
            DeleteModelButton.IsEnabled = !_isBusyModelOperation;
        }
        else
        {
            ModelAssetStatusText.Foreground = new SolidColorBrush(Color.FromRgb(252, 211, 77));
            ModelAssetStatusText.Text = LF("Settings.Model.NotDownloadedFormat", asset.EstimatedDownloadMb);
            DownloadModelButton.Visibility = Visibility.Visible;
            DownloadModelButton.IsEnabled = !_isBusyModelOperation;
            DeleteModelButton.Visibility = asset.IsPackageInstalled ? Visibility.Visible : Visibility.Collapsed;
            DeleteModelButton.IsEnabled = !_isBusyModelOperation;
        }
    }

    private string GetProviderShortName(TtsProviderKind provider) => provider switch
    {
        TtsProviderKind.PiperOnnx => "Piper ONNX",
        TtsProviderKind.WindowsSapi => "Windows SAPI",
        _ => "Silero"
    };

    private async Task<bool> DownloadAssetAsync(TtsProviderKind provider, string lang, string speaker)
    {
        if (provider == TtsProviderKind.WindowsSapi) return true;

        _isBusyModelOperation = true;
        RefreshModelAssetUi();

        var progress = new Progress<string>(msg =>
        {
            WorkerStatusText.Text = msg;
        });

        try
        {
            await _modelManager.EnsureDownloadedAsync(
                provider,
                lang,
                speaker,
                progress,
                _workingSettings.CustomPythonPath,
                _workingSettings.CustomWorkerScriptPath);

            _suppressVoiceSelectionEvents = true;
            try
            {
                PopulateSpeakersForProviderAndLanguage(provider, lang, speaker);
            }
            finally
            {
                _suppressVoiceSelectionEvents = false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Models", $"Failed to download {provider} ({lang}/{speaker})", ex);
            MessageBox.Show(
                LF("Settings.Model.DownloadError", ex.Message),
                "Anti-Silence",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _isBusyModelOperation = false;
            RefreshModelAssetUi();
        }
    }

    private async Task<bool> EnsureAssetReadyWithPromptAsync(TtsProviderKind provider, string lang, string speaker)
    {
        if (provider == TtsProviderKind.WindowsSapi) return true;

        var asset = _modelManager.GetAssetStatus(
            provider,
            lang,
            speaker,
            _workingSettings.CustomPythonPath,
            _workingSettings.CustomWorkerScriptPath);

        if (asset.IsReadyToUse) return true;

        var answer = MessageBox.Show(
            LF("Settings.Model.DownloadPrompt", GetProviderShortName(provider), asset.EstimatedDownloadMb),
            "Anti-Silence",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
        {
            return false;
        }

        return await DownloadAssetAsync(provider, lang, speaker);
    }

    private async void DownloadModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusyModelOperation) return;
        var provider = GetSelectedProvider();
        var lang = GetSelectedLanguage();
        var speaker = GetSelectedSpeakerId(provider, lang);
        await DownloadAssetAsync(provider, lang, speaker);
    }

    private async void DeleteModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusyModelOperation) return;

        var provider = GetSelectedProvider();
        if (provider == TtsProviderKind.WindowsSapi) return;

        var lang = GetSelectedLanguage();
        var speaker = GetSelectedSpeakerId(provider, lang);
        var asset = _modelManager.GetAssetStatus(
            provider,
            lang,
            speaker,
            _workingSettings.CustomPythonPath,
            _workingSettings.CustomWorkerScriptPath);

        var confirm = MessageBox.Show(
            LF("Settings.Model.DeleteConfirm", GetProviderShortName(provider), asset.SpeakerOrVoice),
            "Anti-Silence",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        _isBusyModelOperation = true;
        RefreshModelAssetUi();

        try
        {
            if (provider == TtsProviderKind.SileroSidecar)
            {
                await _processManager.StopAsync();
            }
            else if (provider == TtsProviderKind.PiperOnnx)
            {
                await _piperProcessManager.StopAsync();
            }

            var remaining = _modelManager.DeleteModel(provider, lang, speaker, _workingSettings.CustomWorkerScriptPath);

            var updatedStatus = _modelManager.GetAssetStatus(
                provider,
                lang,
                speaker,
                _workingSettings.CustomPythonPath,
                _workingSettings.CustomWorkerScriptPath);

            if (remaining == 0 && updatedStatus.IsPackageInstalled)
            {
                var pkgPrompt = MessageBox.Show(
                    LF("Settings.Model.UninstallPackagePrompt", GetProviderShortName(provider)),
                    "Anti-Silence",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (pkgPrompt == MessageBoxResult.Yes)
                {
                    var progress = new Progress<string>(msg => WorkerStatusText.Text = msg);
                    await _modelManager.UninstallProviderPackageAsync(
                        provider,
                        progress,
                        _workingSettings.CustomPythonPath,
                        _workingSettings.CustomWorkerScriptPath);
                }
            }

            _suppressVoiceSelectionEvents = true;
            try
            {
                PopulateSpeakersForProviderAndLanguage(provider, lang, speaker);
            }
            finally
            {
                _suppressVoiceSelectionEvents = false;
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Models", $"Failed to delete {provider} model", ex);
            MessageBox.Show(ex.Message, "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusyModelOperation = false;
            RefreshModelAssetUi();
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateVolumeLabels();

    private void UpdateVolumeLabels()
    {
        if (MicVolumeText is null || TtsVolumeText is null || MonitorVolumeText is null) return;
        MicVolumeText.Text = $"{(int)Math.Round(MicVolumeSlider.Value * 100)}%";
        TtsVolumeText.Text = $"{(int)Math.Round(TtsVolumeSlider.Value * 100)}%";
        MonitorVolumeText.Text = $"{(int)Math.Round(MonitorVolumeSlider.Value * 100)}%";
    }

    private void RefreshAudioDevices_Click(object sender, RoutedEventArgs e)
    {
        _workingSettings.PhysicalMicDeviceId = MicDeviceCombo.SelectedValue as string;
        _workingSettings.VirtualCableDeviceId = CableDeviceCombo.SelectedValue as string;
        _workingSettings.MonitorDeviceId = MonitorDeviceCombo.SelectedValue as string;
        RefreshAudioDevices();
    }

    private async void TestVoiceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusyModelOperation) return;
        if (!TryBuildSettingsFromUi(out var temp)) return;

        var ready = await EnsureAssetReadyWithPromptAsync(temp.Provider, temp.Language, temp.Speaker);
        if (!ready) return;

        var sample = temp.Language == "en"
            ? L("Settings.TestPhraseEn")
            : L("Settings.TestPhraseRu");
        _onSave(temp, _workingPresets.ToList());
        _onTestSpeech(sample);
    }

    private async void RestartWorkerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusyModelOperation) return;
        var provider = GetSelectedProvider();
        if (provider == TtsProviderKind.WindowsSapi) return;

        RestartWorkerButton.IsEnabled = false;
        try
        {
            if (provider == TtsProviderKind.PiperOnnx)
            {
                await _piperProcessManager.RestartAsync();
            }
            else
            {
                await _processManager.RestartAsync();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(LF("Settings.RestartWorkerError", ex.Message), "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RefreshModelAssetUi();
        }
    }

    private void CaptureOverlayHotkey_Click(object sender, RoutedEventArgs e)
    {
        SetCaptureTarget(CaptureTarget.OverlayHotkey);
        OverlayHotkeyButton.Content = L("Settings.CaptureComboPrompt");
    }

    private void CaptureStopHotkey_Click(object sender, RoutedEventArgs e)
    {
        SetCaptureTarget(CaptureTarget.StopHotkey);
        StopHotkeyButton.Content = L("Settings.CaptureComboPrompt");
    }

    private void CapturePttKey_Click(object sender, RoutedEventArgs e)
    {
        SetCaptureTarget(CaptureTarget.PttKey);
        PttKeyButton.Content = L("Settings.CaptureKeyPrompt");
    }

    private void CaptureAutocompleteKey_Click(object sender, RoutedEventArgs e)
    {
        SetCaptureTarget(CaptureTarget.AutocompleteKey);
        AutocompleteKeyButton.Content = L("Settings.CaptureAutocompletePrompt");
    }

    private void CapturePresetHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (PresetsEditorList.SelectedItem is not PresetItem) return;
        SetCaptureTarget(CaptureTarget.PresetHotkey);
        PresetHotkeyButton.Content = L("Settings.CaptureShortPrompt");
    }

    private void ClearPresetHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (PresetsEditorList.SelectedItem is not PresetItem item) return;
        item.Hotkey = null;
        PresetsEditorList.Items.Refresh();
        PresetHotkeyButton.Content = "—";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (_helpOpen)
        {
            if (key is Key.Escape or Key.F1)
            {
                e.Handled = true;
                CloseHelp();
                return;
            }

            if (key is Key.Right or Key.Space or Key.Enter)
            {
                e.Handled = true;
                MoveHelpOffset(+1);
                return;
            }

            if (key == Key.Left)
            {
                e.Handled = true;
                MoveHelpOffset(-1);
                return;
            }
        }
        else if (_captureTarget == CaptureTarget.None && key == Key.F1)
        {
            e.Handled = true;
            OpenHelpForCurrentTab();
            return;
        }

        if (_captureTarget == CaptureTarget.None) return;

        e.Handled = true;

        if (key == Key.Escape)
        {
            SetCaptureTarget(CaptureTarget.None);
            RefreshHotkeyButtonLabels();
            return;
        }

        if (_captureTarget != CaptureTarget.PttKey && IsModifierKey(key))
        {
            return;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0) return;

        ApplyCapturedVirtualKey(vk);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_captureTarget is CaptureTarget.None or CaptureTarget.AutocompleteKey) return;

        var vk = e.ChangedButton switch
        {
            MouseButton.Middle => HotkeyBinding.VkMiddleButton,
            MouseButton.XButton1 => HotkeyBinding.VkXButton1,
            MouseButton.XButton2 => HotkeyBinding.VkXButton2,
            _ => 0
        };

        if (vk <= 0) return;

        e.Handled = true;
        ApplyCapturedVirtualKey(vk);
    }

    private void ApplyCapturedVirtualKey(int vk)
    {
        var mods = Keyboard.Modifiers;
        var alt = (mods & ModifierKeys.Alt) != 0;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        var win = (mods & ModifierKeys.Windows) != 0;

        switch (_captureTarget)
        {
            case CaptureTarget.OverlayHotkey:
                _workingSettings.OverlayHotkey = new HotkeyBinding(vk, alt, ctrl, shift, win);
                break;
            case CaptureTarget.StopHotkey:
                _workingSettings.StopSpeechHotkey = new HotkeyBinding(vk, alt, ctrl, shift, win);
                break;
            case CaptureTarget.PttKey:
                _workingSettings.PttVirtualKey = vk;
                break;
            case CaptureTarget.AutocompleteKey:
                _workingSettings.AutocompleteAcceptVirtualKey = vk;
                break;
            case CaptureTarget.PresetHotkey:
                if (PresetsEditorList.SelectedItem is PresetItem item)
                {
                    item.Hotkey = new HotkeyBinding(vk, alt, ctrl, shift, win);
                    PresetsEditorList.Items.Refresh();
                }
                break;
        }

        SetCaptureTarget(CaptureTarget.None);
        RefreshHotkeyButtonLabels();
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin;

    private void RefreshHotkeyButtonLabels()
    {
        OverlayHotkeyButton.Content = _workingSettings.OverlayHotkey.DisplayText;
        StopHotkeyButton.Content = _workingSettings.StopSpeechHotkey.DisplayText;
        PttKeyButton.Content = HotkeyBinding.FormatVirtualKey(_workingSettings.PttVirtualKey);
        AutocompleteKeyButton.Content = HotkeyBinding.FormatVirtualKey(_workingSettings.AutocompleteAcceptVirtualKey);

        if (PresetsEditorList.SelectedItem is PresetItem item)
        {
            PresetHotkeyButton.Content = item.HotkeyDisplay;
        }
        else
        {
            PresetHotkeyButton.Content = "—";
        }
    }

    // ================= Interactive Visual Help Spotlight =================

    private void HelpButton_Click(object sender, RoutedEventArgs e) => OpenHelpForCurrentTab();

    private void CloseHelp_Click(object sender, RoutedEventArgs e) => CloseHelp();

    private void HelpPrev_Click(object sender, RoutedEventArgs e) => MoveHelpOffset(-1);

    private void HelpNext_Click(object sender, RoutedEventArgs e) => MoveHelpOffset(+1);

    private void HelpNextTab_Click(object sender, RoutedEventArgs e)
    {
        if (_helpEntries.Count == 0) return;
        var nextTab = (MainTabControl.SelectedIndex + 1) % MainTabControl.Items.Count;
        var idx = _helpEntries.FindIndex(h => h.TabIndex == nextTab);
        if (idx >= 0)
        {
            ShowHelpEntry(idx);
        }
    }

    private void OpenHelpForCurrentTab()
    {
        if (_helpEntries.Count == 0) return;
        SetCaptureTarget(CaptureTarget.None);
        RefreshHotkeyButtonLabels();

        var tabIdx = Math.Max(0, MainTabControl.SelectedIndex);
        var firstIdx = _helpEntries.FindIndex(h => h.TabIndex == tabIdx);
        if (firstIdx < 0) firstIdx = 0;

        _helpOpen = true;
        HelpOverlayRoot.Visibility = Visibility.Visible;
        ShowHelpEntry(firstIdx);
    }

    private void CloseHelp()
    {
        _helpOpen = false;
        HelpOverlayRoot.Visibility = Visibility.Collapsed;
    }

    private void MoveHelpOffset(int delta)
    {
        if (_helpEntries.Count == 0) return;
        var next = (_currentHelpIndex + delta + _helpEntries.Count) % _helpEntries.Count;
        ShowHelpEntry(next);
    }

    private void ShowHelpEntry(int index)
    {
        if (index < 0 || index >= _helpEntries.Count) return;
        _currentHelpIndex = index;
        var entry = _helpEntries[index];

        if (MainTabControl.SelectedIndex != entry.TabIndex)
        {
            MainTabControl.SelectedIndex = entry.TabIndex;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RenderActiveHelpOverlay);
    }

    private void RenderActiveHelpOverlay()
    {
        if (!_helpOpen || _currentHelpIndex < 0 || _currentHelpIndex >= _helpEntries.Count)
        {
            return;
        }

        var entry = _helpEntries[_currentHelpIndex];
        entry.Target.BringIntoView();
        UpdateLayout();

        var canvasW = HelpCanvas.ActualWidth;
        var canvasH = HelpCanvas.ActualHeight;
        if (canvasW <= 10 || canvasH <= 10)
        {
            return;
        }

        var tabEntries = _helpEntries
            .Select((item, globalIdx) => (item, globalIdx))
            .Where(x => x.item.TabIndex == entry.TabIndex)
            .ToList();

        var localPos = tabEntries.FindIndex(x => x.globalIdx == _currentHelpIndex) + 1;
        HelpStepBadge.Text = LF("Help.StepBadge", L(entry.TabNameKey), localPos, tabEntries.Count);
        HelpTitleText.Text = L(entry.TitleKey);
        HelpBodyText.Text = L(entry.BodyKey);

        var targetRect = GetBoundsRelativeToCanvas(entry.Target);
        targetRect.Inflate(8, 6);
        targetRect.Intersect(new Rect(4, 4, Math.Max(1, canvasW - 8), Math.Max(1, canvasH - 8)));
        targetRect = new Rect(
            Math.Round(targetRect.Left),
            Math.Round(targetRect.Top),
            Math.Max(16, Math.Round(targetRect.Width)),
            Math.Max(16, Math.Round(targetRect.Height)));

        // 1. Cutout spotlight geometry
        var fullGeo = new RectangleGeometry(new Rect(0, 0, canvasW, canvasH));
        var holeGeo = new RectangleGeometry(targetRect, 8, 8);
        HelpDimPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, fullGeo, holeGeo);

        // 2. Highlight border around target
        HelpHighlightBorder.Width = targetRect.Width + 4;
        HelpHighlightBorder.Height = targetRect.Height + 4;
        Canvas.SetLeft(HelpHighlightBorder, targetRect.Left - 2);
        Canvas.SetTop(HelpHighlightBorder, targetRect.Top - 2);

        // 3. Clickable numbered pins on all controls of the current tab
        HelpPinsCanvas.Children.Clear();
        for (var i = 0; i < tabEntries.Count; i++)
        {
            var (tabItem, globalIdx) = tabEntries[i];
            if (!tabItem.Target.IsVisible || tabItem.Target.ActualWidth <= 0) continue;

            var itemRect = GetBoundsRelativeToCanvas(tabItem.Target);
            if (itemRect.Bottom < 36 || itemRect.Top > canvasH - 20) continue;

            var isCurrent = globalIdx == _currentHelpIndex;
            var pin = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(isCurrent ? Color.FromRgb(2, 132, 199) : Color.FromRgb(24, 34, 52)),
                BorderBrush = new SolidColorBrush(isCurrent ? Color.FromRgb(125, 211, 252) : Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                ToolTip = L(tabItem.TitleKey),
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(CultureInfo.InvariantCulture),
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var capturedIdx = globalIdx;
            pin.MouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                ShowHelpEntry(capturedIdx);
            };

            Canvas.SetLeft(pin, Math.Round(Math.Clamp(itemRect.Left - 10, 4, canvasW - 26)));
            Canvas.SetTop(pin, Math.Round(Math.Clamp(itemRect.Top - 10, 4, canvasH - 26)));
            HelpPinsCanvas.Children.Add(pin);
        }

        // 4. Measure and position explanation card above or below the target (snapped to integer pixels)
        HelpCard.Measure(new System.Windows.Size(HelpCard.Width, canvasH));
        var cardW = HelpCard.Width;
        var cardH = Math.Ceiling(HelpCard.DesiredSize.Height);

        var placeBelow = (canvasH - targetRect.Bottom) >= (cardH + 34) || targetRect.Top < (canvasH * 0.48);
        var cardTop = Math.Round(placeBelow
            ? Math.Min(canvasH - cardH - 12, targetRect.Bottom + 24)
            : Math.Max(12, targetRect.Top - cardH - 24));

        var targetCenterX = targetRect.Left + targetRect.Width / 2.0;
        var cardLeft = Math.Round(Math.Clamp(targetCenterX - cardW / 2.0, 14, Math.Max(14, canvasW - cardW - 14)));

        Canvas.SetLeft(HelpCard, cardLeft);
        Canvas.SetTop(HelpCard, cardTop);

        // 5. Connect leader line + anchor dot between highlighted control and card
        var anchorX = Math.Round(Math.Clamp(targetCenterX, targetRect.Left + 12, targetRect.Right - 12));
        var anchorY = Math.Round(placeBelow ? targetRect.Bottom : targetRect.Top);
        var cardConnectX = Math.Round(Math.Clamp(anchorX, cardLeft + 20, cardLeft + cardW - 20));
        var cardConnectY = Math.Round(placeBelow ? cardTop : cardTop + cardH);

        HelpLeaderLine.X1 = anchorX;
        HelpLeaderLine.Y1 = anchorY;
        HelpLeaderLine.X2 = cardConnectX;
        HelpLeaderLine.Y2 = cardConnectY;

        Canvas.SetLeft(HelpLeaderDot, anchorX - 5);
        Canvas.SetTop(HelpLeaderDot, anchorY - 5);
    }

    private Rect GetBoundsRelativeToCanvas(FrameworkElement element)
    {
        try
        {
            var transform = element.TransformToVisual(HelpCanvas);
            return transform.TransformBounds(new Rect(new Point(0, 0), element.RenderSize));
        }
        catch
        {
            return new Rect(20, 60, 200, 36);
        }
    }

    private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MainTabControl.SelectedIndex == 3)
        {
            _presetSpellCheckRenderer.Refresh();
        }
        else if (MainTabControl.SelectedIndex == 4)
        {
            RefreshStatsAndSystemInfo();
        }

        if (!_helpOpen || !ReferenceEquals(e.Source, MainTabControl)) return;
        var tabIdx = MainTabControl.SelectedIndex;
        if (_helpEntries[_currentHelpIndex].TabIndex != tabIdx)
        {
            var idx = _helpEntries.FindIndex(h => h.TabIndex == tabIdx);
            if (idx >= 0) ShowHelpEntry(idx);
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_helpOpen)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RenderActiveHelpOverlay);
        }
    }

    // ================= Presets & Saving =================

    private void PresetsEditorList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _updatingPresetFields = true;
        try
        {
            if (PresetsEditorList.SelectedItem is PresetItem item)
            {
                PresetTextBox.Text = item.Text;
                PresetHotkeyButton.Content = item.HotkeyDisplay;
            }
            else
            {
                PresetTextBox.Text = string.Empty;
                PresetHotkeyButton.Content = "—";
            }
        }
        finally
        {
            _updatingPresetFields = false;
            _presetSpellCheckRenderer.Refresh();
        }
    }

    private void PresetTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingPresetFields) return;
        if (PresetsEditorList.SelectedItem is PresetItem item)
        {
            item.Text = PresetTextBox.Text;
            item.Title = PresetTextBox.Text;
            PresetsEditorList.Items.Refresh();
        }
    }

    private void PlayPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_speechCoordinator.IsSpeaking)
        {
            _speechCoordinator.StopAll();
            return;
        }

        var phrase = PresetsEditorList.SelectedItem is PresetItem selected
            ? selected.Text
            : PresetTextBox.Text;

        if (!string.IsNullOrWhiteSpace(phrase))
        {
            _onTestSpeech(phrase);
        }
    }

    private void PresetsEditorList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PresetsEditorList.SelectedItem is not PresetItem selected || string.IsNullOrWhiteSpace(selected.Text))
        {
            return;
        }

        _onTestSpeech(selected.Text);
    }

    private void AddPreset_Click(object sender, RoutedEventArgs e)
    {
        var defaultText = L("Settings.NewPresetDefault");
        var item = new PresetItem
        {
            Title = defaultText,
            Text = defaultText
        };
        _workingPresets.Add(item);
        PresetsEditorList.SelectedItem = item;
        PresetsEditorList.ScrollIntoView(item);
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (PresetsEditorList.SelectedItem is not PresetItem item) return;
        _workingPresets.Remove(item);
        if (_workingPresets.Count > 0)
        {
            PresetsEditorList.SelectedIndex = 0;
        }
    }

    private void ResetPresets_Click(object sender, RoutedEventArgs e)
    {
        _workingPresets.Clear();
        foreach (var item in PresetItem.CreateDefaults(_workingSettings.UiLanguage))
        {
            _workingPresets.Add(item);
        }

        if (_workingPresets.Count > 0)
        {
            PresetsEditorList.SelectedIndex = 0;
        }
    }

    private bool TryBuildSettingsFromUi(out AppSettings result)
    {
        result = _workingSettings.Clone();

        if (!int.TryParse(LatencyBox.Text, out var latency) || latency < 10 || latency > 200)
        {
            MessageBox.Show(L("Settings.LatencyValidation"), "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (!int.TryParse(PttPreDelayBox.Text, out var preDelay) || preDelay < 0 || preDelay > 2000)
        {
            MessageBox.Show(L("Settings.PreDelayValidation"), "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (!int.TryParse(PttPostDelayBox.Text, out var postDelay) || postDelay < 0 || postDelay > 3000)
        {
            MessageBox.Show(L("Settings.PostDelayValidation"), "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        result.UiLanguage = UiLanguageCombo.SelectedValue is string uiLang
            ? LocalizationService.NormalizeCode(uiLang)
            : _workingSettings.UiLanguage;
        result.Provider = GetSelectedProvider();
        result.Language = GetSelectedLanguage();
        result.Speaker = GetSelectedSpeakerId(result.Provider, result.Language);
        result.SampleRate = SampleRateCombo.SelectedItem is int sr ? sr : 48000;
        result.NormalizeText = NormalizeTextCheck.IsChecked == true;
        result.StartWithWindows = StartWithWindowsCheck.IsChecked == true;

        result.PhysicalMicDeviceId = MicDeviceCombo.SelectedValue as string;
        result.VirtualCableDeviceId = CableDeviceCombo.SelectedValue as string;
        result.MonitorDeviceId = MonitorDeviceCombo.SelectedValue as string;
        result.MicPassthroughEnabled = MicPassthroughCheck.IsChecked == true;
        result.SelfMonitorEnabled = SelfMonitorCheck.IsChecked == true;
        result.MicVolume = (float)MicVolumeSlider.Value;
        result.TtsCableVolume = (float)TtsVolumeSlider.Value;
        result.SelfMonitorVolume = (float)MonitorVolumeSlider.Value;
        result.WasapiLatencyMs = latency;

        result.GlobalPresetHotkeysEnabled = GlobalPresetHotkeysCheck.IsChecked == true;
        result.OverlayNoActivateMode = OverlayNoActivateCheck.IsChecked == true;
        result.AutocompleteEnabled = AutocompleteEnabledCheck.IsChecked == true;
        result.PttEnabled = PttEnabledCheck.IsChecked == true;
        result.PttPreDelayMs = preDelay;
        result.PttPostDelayMs = postDelay;

        if (result.PttEnabled && result.PttVirtualKey > 0 && HasPttSingleKeyConflict(result, _workingPresets))
        {
            MessageBox.Show(
                LF("Settings.PttConflictValidation", HotkeyBinding.FormatVirtualKey(result.PttVirtualKey)),
                "Anti-Silence",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    private static bool HasPttSingleKeyConflict(AppSettings settings, IEnumerable<PresetItem> presets)
    {
        var pttVk = settings.PttVirtualKey;
        if (pttVk <= 0) return false;

        static bool IsSameUnmodifiedKey(HotkeyBinding? hk, int vk) =>
            hk is { IsValid: true, Win32Modifiers: 0 } && hk.VirtualKey == vk;

        if (IsSameUnmodifiedKey(settings.OverlayHotkey, pttVk) ||
            IsSameUnmodifiedKey(settings.StopSpeechHotkey, pttVk))
        {
            return true;
        }

        if (settings.GlobalPresetHotkeysEnabled &&
            presets.Any(p => !string.IsNullOrWhiteSpace(p.Text) && IsSameUnmodifiedKey(p.Hotkey, pttVk)))
        {
            return true;
        }

        return false;
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusyModelOperation) return;
        if (!TryBuildSettingsFromUi(out var updated)) return;

        if (updated.Provider != TtsProviderKind.WindowsSapi)
        {
            var asset = _modelManager.GetAssetStatus(
                updated.Provider,
                updated.Language,
                updated.Speaker,
                updated.CustomPythonPath,
                updated.CustomWorkerScriptPath);

            if (!asset.IsReadyToUse)
            {
                var answer = MessageBox.Show(
                    LF("Settings.Model.DownloadPrompt", GetProviderShortName(updated.Provider), asset.EstimatedDownloadMb),
                    "Anti-Silence",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (answer == MessageBoxResult.Cancel)
                {
                    return;
                }

                if (answer == MessageBoxResult.Yes)
                {
                    var ok = await DownloadAssetAsync(updated.Provider, updated.Language, updated.Speaker);
                    if (!ok) return;
                }
            }
        }

        var presetsList = _workingPresets
            .Where(p => !string.IsNullOrWhiteSpace(p.Text))
            .Select(p => p.Clone())
            .ToList();

        _onSave(updated, presetsList);
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    private void OnSileroWorkerStatusChanged(SileroWorkerStatus status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (GetSelectedProvider() == TtsProviderKind.SileroSidecar)
            {
                RefreshModelAssetUi();
            }
        });
    }

    private void OnPiperWorkerStatusChanged(SileroWorkerStatus status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (GetSelectedProvider() == TtsProviderKind.PiperOnnx)
            {
                RefreshModelAssetUi();
            }
        });
    }

    private void OnAudioDevicesChanged()
    {
        Dispatcher.BeginInvoke(RefreshAudioDevices);
    }

    private void OnSpeakingStateChanged(bool isSpeaking)
    {
        Dispatcher.BeginInvoke(() => UpdatePlayPresetButton(isSpeaking));
    }

    private void UpdatePlayPresetButton(bool isSpeaking)
    {
        if (isSpeaking)
        {
            PlayPresetButton.Content = L("Settings.StopPreset");
            PlayPresetButton.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            PlayPresetButton.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
        }
        else
        {
            PlayPresetButton.Content = L("Settings.PlayPreset");
            PlayPresetButton.Background = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            PlayPresetButton.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
        }
    }

    // ================= Stats, System Info, Logs & Soft/Full Reset =================

    private void OnStatsChanged()
    {
        Dispatcher.BeginInvoke(RefreshStatsAndSystemInfo);
    }

    private void RefreshStatsAndSystemInfo()
    {
        var stats = _statsTracker.GetSnapshot();

        StatTotalPhrasesText.Text = stats.TotalPhrasesSpoken.ToString("N0", CultureInfo.CurrentCulture);
        StatTotalCharsText.Text = stats.TotalCharactersSpoken.ToString("N0", CultureInfo.CurrentCulture);
        StatPresetsVsCustomText.Text = $"{stats.PresetPhrasesSpoken} / {stats.CustomPhrasesSpoken}";
        StatCacheHitsText.Text = stats.CacheHitsCount.ToString("N0", CultureInfo.CurrentCulture);
        StatOverlayOpensText.Text = stats.OverlayOpensCount.ToString("N0", CultureInfo.CurrentCulture);
        StatPanicStopsText.Text = stats.EmergencyStopsCount.ToString("N0", CultureInfo.CurrentCulture);

        SysModeText.Text = _runtimeEnv.IsDevMode
            ? L("Settings.Sys.ModeDev")
            : L("Settings.Sys.ModeRelease");
        SysCacheText.Text = LF("Settings.Sys.CacheFormat", _cache.Count, _cache.CurrentBytes / (1024.0 * 1024.0));
        SysConfigDirText.Text = _configStore.ConfigDirectory;
        SysWorkerDirText.Text = _processManager.TryGetWorkerDirectory() ?? L("Settings.Sys.NotFound");
        SysLogFileText.Text = string.IsNullOrWhiteSpace(_logger.LogFilePath)
            ? L("Settings.Sys.NotFound")
            : _logger.LogFilePath;
        RunSetupConsoleButton.IsEnabled = _runtimeEnv.SetupScriptPath is not null;
    }

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(_configStore.ConfigDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", _configStore.ConfigDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenLogFile_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_logger.LogFilePath)) return;

        try
        {
            if (!string.IsNullOrWhiteSpace(_logger.LogsDirectory))
            {
                System.IO.Directory.CreateDirectory(_logger.LogsDirectory);
            }

            if (!System.IO.File.Exists(_logger.LogFilePath))
            {
                System.IO.File.WriteAllText(_logger.LogFilePath, string.Empty);
            }

            Process.Start(new ProcessStartInfo(_logger.LogFilePath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_logger.LogsDirectory)) return;

        try
        {
            System.IO.Directory.CreateDirectory(_logger.LogsDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", _logger.LogsDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RunSetupConsole_Click(object sender, RoutedEventArgs e)
    {
        if (_runtimeEnv.SetupScriptPath is null) return;

        RunSetupConsoleButton.IsEnabled = false;
        try
        {
            _logger.Info("Setup", "Interactive setup console launched from Settings.");
            var ok = await FirstRunBootstrapper.RunInteractiveSetupConsoleAsync(_runtimeEnv);
            if (ok)
            {
                var reloadedSettings = _configStore.LoadSettings();
                var reloadedPresets = _configStore.LoadPresets(reloadedSettings.UiLanguage);

                _workingSettings = reloadedSettings.Clone();
                _workingPresets = new ObservableCollection<PresetItem>(reloadedPresets.Select(p => p.Clone()));

                _suppressUiLangEvent = true;
                UiLanguageCombo.SelectedValue = LocalizationService.NormalizeCode(_workingSettings.UiLanguage);
                _suppressUiLangEvent = false;

                _onSave(_workingSettings, reloadedPresets);
                RefreshProviderOptions(_workingSettings.Provider);
                LoadFromSettings(_workingSettings);
                RefreshAudioDevices();
            }

            RefreshStatsAndSystemInfo();
        }
        finally
        {
            RunSetupConsoleButton.IsEnabled = _runtimeEnv.SetupScriptPath is not null;
        }
    }

    private void SoftReset_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            L("Settings.Reset.SoftConfirm"),
            "Anti-Silence",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var preservedUiLang = LocalizationService.NormalizeCode(
            UiLanguageCombo.SelectedValue as string ?? _workingSettings.UiLanguage);

        var softSettings = new AppSettings
        {
            FirstRunCompleted = true,
            UiLanguage = preservedUiLang,
            Language = preservedUiLang,
            Speaker = preservedUiLang == "en" ? "en_0" : "aidar",
            LastOverlayColumn = OverlayColumn.Presets
        };

        var softPresets = PresetItem.CreateDefaults(preservedUiLang);
        _historyService.Clear();

        _workingSettings = softSettings.Clone();
        _workingPresets = new ObservableCollection<PresetItem>(softPresets.Select(p => p.Clone()));

        LoadFromSettings(_workingSettings);
        RefreshAudioDevices();
        RefreshStatsAndSystemInfo();

        _logger.Info("Config", $"Soft reset performed (preserved language={preservedUiLang}).");
        _onSave(softSettings, softPresets);

        MessageBox.Show(
            L("Settings.Reset.SoftDone"),
            "Anti-Silence",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void FullReset_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            L("Settings.Reset.FullConfirm"),
            "Anti-Silence",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        _onFullFactoryReset();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        SetCaptureTarget(CaptureTarget.None);
        _processManager.StatusChanged -= OnSileroWorkerStatusChanged;
        _piperProcessManager.StatusChanged -= OnPiperWorkerStatusChanged;
        _audioMixer.DevicesChanged -= OnAudioDevicesChanged;
        _speechCoordinator.SpeakingStateChanged -= OnSpeakingStateChanged;
        _statsTracker.StatsChanged -= OnStatsChanged;
    }
}
