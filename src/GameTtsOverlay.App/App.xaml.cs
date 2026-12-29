using System.Diagnostics;
using System.IO;
using System.Windows;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Autocomplete;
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
using Application = System.Windows.Application;
using Forms = System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;

namespace GameTtsOverlay.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private JsonConfigStore? _configStore;
    private FileAppLogger? _logger;
    private StatsTrackerService? _statsTracker;
    private PhraseHistoryService? _historyService;
    private UserVocabularyService? _userVocab;
    private SmartAutocompleteService? _autocompleteService;
    private RuntimeEnvironmentInfo? _runtimeEnv;
    private AppSettings _settings = new();
    private List<PresetItem> _presets = new();

    private TtsLruCache? _cache;
    private SileroProcessManager? _processManager;
    private AudioMixerService? _audioMixer;
    private PttController? _pttController;
    private WindowFocusService? _focusService;
    private GlobalHotkeyService? _hotkeyService;
    private SpeechCoordinatorService? _speechCoordinator;
    private BilingualSpellCheckService? _spellCheckService;
    private TrayIconManager? _trayManager;
    private OverlayWindow? _overlayWindow;
    private SettingsWindow? _settingsWindow;
    private TrayHintToastWindow? _trayToastWindow;
    private bool _isExiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _configStore = new JsonConfigStore(AppContext.BaseDirectory);
        _logger = new FileAppLogger(AppContext.BaseDirectory);
        _settings = _configStore.LoadSettings();
        _runtimeEnv = FirstRunBootstrapper.DetectEnvironment();

        var localesDir = Path.Combine(AppContext.BaseDirectory, "Locales");
        LocalizationService.InitializeGlobal(localesDir, _settings.UiLanguage);
        ApplyToResources(Resources);

        _singleInstanceMutex = new Mutex(true, "AntiSilence_GameTtsOverlay_Mutex", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(L("App.AlreadyRunning"), "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var skipFirstRun = e.Args.Any(a => string.Equals(a, "--skip-first-run", StringComparison.OrdinalIgnoreCase));
        if (!_settings.FirstRunCompleted && !skipFirstRun)
        {
            if (_runtimeEnv.SetupScriptPath is not null)
            {
                _logger.Info("Startup", $"First run detected (mode={(_runtimeEnv.IsDevMode ? "Dev" : "Release")}); launching setup console.");
                var setupOk = await FirstRunBootstrapper.RunInteractiveSetupConsoleAsync(_runtimeEnv);
                if (!setupOk)
                {
                    _logger.Warn("Startup", "Setup console exited without completion; shutting down.");
                    Shutdown();
                    return;
                }

                _settings = _configStore.LoadSettings();
                LocalizationService.Instance.SetLanguage(_settings.UiLanguage);
                ApplyToResources(Resources);
            }

            if (!_settings.FirstRunCompleted)
            {
                _settings.FirstRunCompleted = true;
                _configStore.SaveSettings(_settings);
            }
        }

        _presets = _configStore.LoadPresets(_settings.UiLanguage);
        _statsTracker = new StatsTrackerService(_configStore);
        _historyService = new PhraseHistoryService(_configStore);
        _userVocab = new UserVocabularyService(_configStore);
        _autocompleteService = new SmartAutocompleteService(_userVocab, _presets);
        _historyService.HistoryChanged += () => Dispatcher.BeginInvoke(() =>
            _overlayWindow?.UpdateHistory(_historyService.GetSnapshot()));

        LocalizationService.Instance.LanguageChanged += _ => Dispatcher.BeginInvoke(() =>
        {
            ApplyToResources(Resources);
            _trayManager?.RefreshLocalization();
            _overlayWindow?.RefreshLocalizedLabels();
            if (_processManager is not null)
            {
                _trayManager?.UpdateState(FormatWorkerStatus(_processManager.CurrentStatus), _settings.MicPassthroughEnabled, _settings.PttEnabled);
            }
        });

        DispatcherUnhandledException += (_, args) =>
        {
            _logger?.Error("Unhandled", "Unhandled UI exception", args.Exception);
            _pttController?.ForceRelease();
            _trayManager?.ShowBalloon(L("Common.Error"), args.Exception.Message, Forms.ToolTipIcon.Error);
            args.Handled = true;
        };

        _cache = new TtsLruCache(_settings.CacheMaxItems, (long)_settings.CacheMaxMegabytes * 1024 * 1024);
        _cache.CacheHit += () => _statsTracker?.RecordCacheHit();
        _processManager = new SileroProcessManager(logger: _logger);
        _processManager.Configure(
            _settings.WorkerPort,
            _settings.Language,
            _settings.WorkerDevice,
            _settings.CustomPythonPath,
            _settings.CustomWorkerScriptPath);

        ITtsProvider[] providers =
        [
            new SileroSidecarTtsProvider(_processManager, _cache, logger: _logger),
            new SapiTtsProvider(),
            new PiperOnnxTtsProvider()
        ];

        _audioMixer = new AudioMixerService();
        _audioMixer.ApplySettings(_settings);
        _logger.Info(
            "Startup",
            $"Started (mode={(_runtimeEnv.IsDevMode ? "Dev" : "Release")}, ui={_settings.UiLanguage}, tts={_settings.Language}/{_settings.Speaker}@{_settings.SampleRate}Hz, cable={_audioMixer.ActiveCableName}, mic={_audioMixer.ActiveMicName})");

        _pttController = new PttController(_logger);
        _pttController.Configure(_settings);

        _focusService = new WindowFocusService();
        _spellCheckService = new BilingualSpellCheckService();
        _spellCheckService.UpdateLearnedWhitelist(_userVocab.GetLearnedWordsOrdered());
        _userVocab.VocabularyChanged += () =>
            _spellCheckService?.UpdateLearnedWhitelist(_userVocab.GetLearnedWordsOrdered());
        _speechCoordinator = new SpeechCoordinatorService(providers, _audioMixer, _pttController, _settings);
        _speechCoordinator.SpeechError += err =>
        {
            _logger?.Error("Speech", err);
            Dispatcher.BeginInvoke(() =>
                _trayManager?.ShowBalloon(L("App.SpeechErrorTitle"), err, Forms.ToolTipIcon.Warning));
        };

        _overlayWindow = new OverlayWindow(
            _focusService,
            _spellCheckService,
            _autocompleteService,
            (phrases, addToHistory) => EnqueueOverlayPhrases(phrases, addToHistory),
            () => Dispatcher.BeginInvoke(new Action(OpenSettings)),
            onActiveColumnChanged: column =>
            {
                _settings.LastOverlayColumn = column;
                _configStore?.SaveSettings(_settings);
            });
        _overlayWindow.UpdateMetadata(_settings, _presets, _historyService.GetSnapshot(), _processManager.CurrentStatus);

        _trayManager = new TrayIconManager(
            onOpenOverlay: () => Dispatcher.BeginInvoke(new Action(ToggleOverlay)),
            onStopSpeech: () =>
            {
                if (_speechCoordinator.IsSpeaking)
                {
                    _logger?.Info("Speech", "Emergency stop triggered from tray.");
                }
                _statsTracker?.RecordEmergencyStop();
                _speechCoordinator.StopAll();
            },
            onTogglePassthrough: enabled =>
            {
                _settings.MicPassthroughEnabled = enabled;
                ApplyAndPersistSettings(_settings, _presets);
            },
            onTogglePtt: enabled =>
            {
                _settings.PttEnabled = enabled;
                ApplyAndPersistSettings(_settings, _presets);
            },
            onOpenSettings: () => Dispatcher.BeginInvoke(new Action(OpenSettings)),
            onExit: () => Dispatcher.BeginInvoke(new Action(Shutdown)));

        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.OverlayHotkeyPressed += () =>
        {
            if (_settingsWindow is { IsVisible: true, IsCapturingHotkey: true }) return;
            if (_pttController is { ActiveDownVirtualKey: > 0 } ptt &&
                _settings.OverlayHotkey is { Win32Modifiers: 0 } ov &&
                ov.VirtualKey == ptt.ActiveDownVirtualKey)
            {
                return;
            }
            ToggleOverlay();
        };
        _hotkeyService.StopHotkeyPressed += () =>
        {
            if (_settingsWindow is { IsVisible: true, IsCapturingHotkey: true }) return;
            if (_speechCoordinator.IsSpeaking)
            {
                _logger?.Info("Speech", $"Emergency stop hotkey pressed ({_settings.StopSpeechHotkey.DisplayText}).");
            }
            _statsTracker?.RecordEmergencyStop();
            _speechCoordinator.StopAll();
        };
        _hotkeyService.PresetHotkeyPressed += preset =>
        {
            if (_settingsWindow is { IsVisible: true, IsCapturingHotkey: true }) return;
            if (_pttController is { ActiveDownVirtualKey: > 0 } ptt &&
                preset.Hotkey is { Win32Modifiers: 0 } hk &&
                hk.VirtualKey == ptt.ActiveDownVirtualKey)
            {
                return;
            }
            if (_overlayWindow is { IsVisible: true })
            {
                _overlayWindow.HideOverlay();
            }
            EnqueueTrackedSpeech(preset.Text, explicitIsPreset: true);
        };

        var (_, _, hotkeyError) = _hotkeyService.ApplyHotkeys(
            _settings.OverlayHotkey,
            _settings.StopSpeechHotkey,
            _presets,
            _settings.GlobalPresetHotkeysEnabled,
            _settings.PttEnabled ? _settings.PttVirtualKey : null);
        if (!string.IsNullOrEmpty(hotkeyError))
        {
            _logger.Warn("Hotkeys", hotkeyError);
            _trayManager.ShowBalloon(L("App.HotkeysTitle"), hotkeyError, Forms.ToolTipIcon.Warning);
        }

        _processManager.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            _overlayWindow?.UpdateMetadata(_settings, _presets, _historyService!.GetSnapshot(), status);
            _trayManager?.UpdateState(FormatWorkerStatus(status), _settings.MicPassthroughEnabled, _settings.PttEnabled);
        });

        _trayManager.UpdateState(L("App.StartingSilero"), _settings.MicPassthroughEnabled, _settings.PttEnabled);
        ShowTrayToast(
            L("Tray.StartupToastTitle"),
            LF("Tray.StartupToastBody", _settings.OverlayHotkey.DisplayText));

        if (_settings.Provider == TtsProviderKind.SileroSidecar)
        {
            try
            {
                await _processManager.EnsureStartedAsync();
            }
            catch (Exception ex)
            {
                _logger.Error("Worker", "Initial worker startup failed", ex);
                _trayManager.ShowBalloon(L("App.WorkerTitle"), ex.Message, Forms.ToolTipIcon.Warning);
            }
        }
    }

    private void ToggleOverlay()
    {
        if (_overlayWindow is null) return;

        if (_overlayWindow.IsVisible)
        {
            _overlayWindow.HideOverlay();
        }
        else
        {
            _statsTracker?.RecordOverlayOpen();
            _overlayWindow.UpdateMetadata(_settings, _presets, _historyService!.GetSnapshot(), _processManager!.CurrentStatus);
            _overlayWindow.ShowOverlay();
        }
    }

    private void EnqueueOverlayPhrases(IReadOnlyList<string> phrases, bool addToHistory)
    {
        if (phrases is null || phrases.Count == 0 || _speechCoordinator is null) return;

        foreach (var raw in phrases)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();

            if (addToHistory)
            {
                _historyService?.RecordPhrase(trimmed);
                _userVocab?.RecordPhraseWords(trimmed);
                _statsTracker?.RecordPhrase(trimmed, isPreset: false);
            }
            else
            {
                _statsTracker?.RecordPhrase(trimmed, isPreset: true);
            }

            _speechCoordinator.EnqueueSpeak(trimmed);
        }
    }

    private void EnqueueTrackedSpeech(string phrase, bool? explicitIsPreset = null)
    {
        if (string.IsNullOrWhiteSpace(phrase) || _speechCoordinator is null) return;

        var trimmed = phrase.Trim();
        var isPreset = explicitIsPreset ?? _presets.Any(p =>
            string.Equals(p.Text?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));

        _statsTracker?.RecordPhrase(trimmed, isPreset);
        _speechCoordinator.EnqueueSpeak(trimmed);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _settings,
            _presets,
            _audioMixer!,
            _processManager!,
            _speechCoordinator!,
            _spellCheckService!,
            _configStore!,
            _logger!,
            _cache!,
            _statsTracker!,
            _historyService!,
            _runtimeEnv!,
            (updatedSettings, updatedPresets) => ApplyAndPersistSettings(updatedSettings, updatedPresets),
            phrase => EnqueueTrackedSpeech(phrase),
            onFullFactoryReset: PerformFullFactoryReset,
            onUiLanguageChanged: newUiLang =>
            {
                var prevLang = _settings.UiLanguage;
                _settings.UiLanguage = newUiLang;
                LocalizationService.Instance.SetLanguage(newUiLang);
                _configStore?.SaveSettings(_settings);
                if (!string.Equals(prevLang, newUiLang, StringComparison.OrdinalIgnoreCase))
                {
                    _logger?.Info("Config", $"UI language changed: {prevLang} -> {newUiLang}");
                }
            },
            onCaptureStateChanged: capturing => _hotkeyService?.SetSuspended(capturing));

        _settingsWindow.Closed += (_, _) =>
        {
            _hotkeyService?.SetSuspended(false);
            _settingsWindow = null;
            if (!_isExiting)
            {
                ShowTrayToast(L("Tray.ToastTitle"), L("Tray.ToastBody"));
            }
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowTrayToast(string title, string body)
    {
        try
        {
            _trayToastWindow?.Close();
        }
        catch
        {
        }

        var toast = new TrayHintToastWindow(title, body);
        _trayToastWindow = toast;
        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayToastWindow, toast))
            {
                _trayToastWindow = null;
            }
        };
        toast.Show();
    }

    private void ApplyAndPersistSettings(AppSettings updatedSettings, List<PresetItem> updatedPresets)
    {
        var changes = DescribeMeaningfulChanges(_settings, updatedSettings, _presets, updatedPresets);

        var portOrDeviceChanged =
            updatedSettings.WorkerPort != _settings.WorkerPort ||
            !string.Equals(updatedSettings.WorkerDevice, _settings.WorkerDevice, StringComparison.OrdinalIgnoreCase);

        var uiLangChanged = !string.Equals(
            LocalizationService.NormalizeCode(updatedSettings.UiLanguage),
            LocalizationService.Instance.CurrentLanguage,
            StringComparison.OrdinalIgnoreCase);

        _settings = updatedSettings.Clone();
        _settings.FirstRunCompleted = true;
        _presets = updatedPresets.Select(p => p.Clone()).ToList();

        if (uiLangChanged)
        {
            LocalizationService.Instance.SetLanguage(_settings.UiLanguage);
        }

        _configStore?.SaveSettings(_settings);
        _configStore?.SavePresets(_presets);

        if (changes.Count > 0)
        {
            _logger?.Info("Config", $"Parameters updated: {string.Join("; ", changes)}");
        }

        _cache?.UpdateLimits(_settings.CacheMaxItems, (long)_settings.CacheMaxMegabytes * 1024 * 1024);
        _autocompleteService?.UpdatePresetWords(_presets);
        _pttController?.Configure(_settings);
        _audioMixer?.ApplySettings(_settings);
        _speechCoordinator?.UpdateSettings(_settings);

        if (_hotkeyService is not null)
        {
            var (_, _, err) = _hotkeyService.ApplyHotkeys(
                _settings.OverlayHotkey,
                _settings.StopSpeechHotkey,
                _presets,
                _settings.GlobalPresetHotkeysEnabled,
                _settings.PttEnabled ? _settings.PttVirtualKey : null);
            if (!string.IsNullOrEmpty(err))
            {
                _logger?.Warn("Hotkeys", err);
                _trayManager?.ShowBalloon(L("App.HotkeysTitle"), err, Forms.ToolTipIcon.Warning);
            }
        }

        _processManager?.Configure(
            _settings.WorkerPort,
            _settings.Language,
            _settings.WorkerDevice,
            _settings.CustomPythonPath,
            _settings.CustomWorkerScriptPath);

        if (portOrDeviceChanged && _settings.Provider == TtsProviderKind.SileroSidecar && _processManager is not null)
        {
            _ = _processManager.RestartAsync();
        }

        if (_processManager is not null && _historyService is not null)
        {
            _overlayWindow?.UpdateMetadata(_settings, _presets, _historyService.GetSnapshot(), _processManager.CurrentStatus);
            _trayManager?.UpdateState(FormatWorkerStatus(_processManager.CurrentStatus), _settings.MicPassthroughEnabled, _settings.PttEnabled);
        }
    }

    private static List<string> DescribeMeaningfulChanges(
        AppSettings prev,
        AppSettings next,
        IReadOnlyList<PresetItem> prevPresets,
        IReadOnlyList<PresetItem> nextPresets)
    {
        var diffs = new List<string>();

        if (prev.Provider != next.Provider)
            diffs.Add($"provider={prev.Provider}->{next.Provider}");
        if (!string.Equals(prev.Language, next.Language, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"ttsLang={prev.Language}->{next.Language}");
        if (!string.Equals(prev.Speaker, next.Speaker, StringComparison.Ordinal))
            diffs.Add($"speaker={prev.Speaker}->{next.Speaker}");
        if (prev.SampleRate != next.SampleRate)
            diffs.Add($"sampleRate={prev.SampleRate}->{next.SampleRate}");
        if (prev.NormalizeText != next.NormalizeText)
            diffs.Add($"normalize={prev.NormalizeText}->{next.NormalizeText}");
        if (!prev.OverlayHotkey.Equals(next.OverlayHotkey))
            diffs.Add($"overlayHotkey={prev.OverlayHotkey.DisplayText}->{next.OverlayHotkey.DisplayText}");
        if (!prev.StopSpeechHotkey.Equals(next.StopSpeechHotkey))
            diffs.Add($"stopHotkey={prev.StopSpeechHotkey.DisplayText}->{next.StopSpeechHotkey.DisplayText}");
        if (prev.GlobalPresetHotkeysEnabled != next.GlobalPresetHotkeysEnabled)
            diffs.Add($"globalPresets={prev.GlobalPresetHotkeysEnabled}->{next.GlobalPresetHotkeysEnabled}");
        if (prev.OverlayNoActivateMode != next.OverlayNoActivateMode)
            diffs.Add($"overlayNoActivate={prev.OverlayNoActivateMode}->{next.OverlayNoActivateMode}");
        if (prev.AutocompleteEnabled != next.AutocompleteEnabled)
            diffs.Add($"autocomplete={prev.AutocompleteEnabled}->{next.AutocompleteEnabled}");
        if (prev.AutocompleteAcceptVirtualKey != next.AutocompleteAcceptVirtualKey)
            diffs.Add($"autocompleteKey={HotkeyBinding.FormatVirtualKey(prev.AutocompleteAcceptVirtualKey)}->{HotkeyBinding.FormatVirtualKey(next.AutocompleteAcceptVirtualKey)}");
        if (prev.PttEnabled != next.PttEnabled)
            diffs.Add($"pttEnabled={prev.PttEnabled}->{next.PttEnabled}");
        if (prev.PttVirtualKey != next.PttVirtualKey)
            diffs.Add($"pttKey={HotkeyBinding.FormatVirtualKey(prev.PttVirtualKey)}->{HotkeyBinding.FormatVirtualKey(next.PttVirtualKey)}");
        if (prev.PttPreDelayMs != next.PttPreDelayMs || prev.PttPostDelayMs != next.PttPostDelayMs)
            diffs.Add($"pttDelays={prev.PttPreDelayMs}/{prev.PttPostDelayMs}ms->{next.PttPreDelayMs}/{next.PttPostDelayMs}ms");
        if (prev.MicPassthroughEnabled != next.MicPassthroughEnabled)
            diffs.Add($"micPassthrough={prev.MicPassthroughEnabled}->{next.MicPassthroughEnabled}");
        if (prev.SelfMonitorEnabled != next.SelfMonitorEnabled)
            diffs.Add($"selfMonitor={prev.SelfMonitorEnabled}->{next.SelfMonitorEnabled}");
        if (Math.Abs(prev.MicVolume - next.MicVolume) > 0.005f ||
            Math.Abs(prev.TtsCableVolume - next.TtsCableVolume) > 0.005f ||
            Math.Abs(prev.SelfMonitorVolume - next.SelfMonitorVolume) > 0.005f)
            diffs.Add($"volumes(mic/tts/mon)={prev.MicVolume:F2}/{prev.TtsCableVolume:F2}/{prev.SelfMonitorVolume:F2}->{next.MicVolume:F2}/{next.TtsCableVolume:F2}/{next.SelfMonitorVolume:F2}");
        if (prev.WasapiLatencyMs != next.WasapiLatencyMs)
            diffs.Add($"latency={prev.WasapiLatencyMs}->{next.WasapiLatencyMs}ms");
        if (prev.PhysicalMicDeviceId != next.PhysicalMicDeviceId ||
            prev.VirtualCableDeviceId != next.VirtualCableDeviceId ||
            prev.MonitorDeviceId != next.MonitorDeviceId)
            diffs.Add("audioDevicesChanged");

        var presetsModified = prevPresets.Count != nextPresets.Count ||
                              !prevPresets.Zip(nextPresets).All(pair =>
                                  string.Equals(pair.First.Text, pair.Second.Text, StringComparison.Ordinal) &&
                                  Equals(pair.First.Hotkey, pair.Second.Hotkey));
        if (presetsModified)
            diffs.Add($"presets={prevPresets.Count}->{nextPresets.Count} (updated)");

        return diffs;
    }

    private void PerformFullFactoryReset()
    {
        _isExiting = true;
        _logger?.Warn("Config", "Full factory reset initiated; clearing configs/stats and restarting.");

        try { _settingsWindow?.Close(); } catch { }
        try { _overlayWindow?.Close(); } catch { }

        _speechCoordinator?.StopAll();
        _cache?.Clear();
        _statsTracker?.ResetAll();
        _historyService?.Clear();
        _userVocab?.Clear();

        if (_configStore is not null)
        {
            var factorySettings = new AppSettings
            {
                FirstRunCompleted = false,
                UiLanguage = "ru",
                Language = "ru",
                Speaker = "aidar",
                LastOverlayColumn = OverlayColumn.Presets
            };
            _configStore.SaveSettings(factorySettings);
            _configStore.SavePresets(PresetItem.CreateDefaults("ru"));

            try
            {
                if (File.Exists(_configStore.StatsPath))
                {
                    File.Delete(_configStore.StatsPath);
                }

                if (File.Exists(_configStore.HistoryPath))
                {
                    File.Delete(_configStore.HistoryPath);
                }

                if (File.Exists(_configStore.UserVocabPath))
                {
                    File.Delete(_configStore.UserVocabPath);
                }
            }
            catch
            {
            }
        }

        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c timeout /t 2 /nobreak >nul & start \"\" \"{exePath}\"",
                    WorkingDirectory = AppContext.BaseDirectory,
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            catch
            {
            }
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _logger?.Info("App", "Application shutting down.");
        try { _trayToastWindow?.Close(); } catch { }
        _hotkeyService?.Dispose();
        _pttController?.ForceRelease();

        if (_speechCoordinator is not null)
        {
            try
            {
                _speechCoordinator.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }

        _spellCheckService?.Dispose();
        _pttController?.Dispose();
        _audioMixer?.Dispose();
        _trayManager?.Dispose();
        _processManager?.Dispose();

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
        }
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
