using System.Windows;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Core.Configuration;
using GameTtsOverlay.Core.Localization;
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
        _settings = _configStore.LoadSettings();
        _presets = _configStore.LoadPresets(_settings.UiLanguage);

        LocalizationService.InitializeGlobal(System.IO.Path.Combine(AppContext.BaseDirectory, "Locales"), _settings.UiLanguage);
        ApplyToResources(Resources);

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

        _singleInstanceMutex = new Mutex(true, "AntiSilence_GameTtsOverlay_Mutex", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(L("App.AlreadyRunning"), "Anti-Silence", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            _pttController?.ForceRelease();
            _trayManager?.ShowBalloon(L("Common.Error"), args.Exception.Message, Forms.ToolTipIcon.Error);
            args.Handled = true;
        };

        _cache = new TtsLruCache(_settings.CacheMaxItems, (long)_settings.CacheMaxMegabytes * 1024 * 1024);
        _processManager = new SileroProcessManager();
        _processManager.Configure(
            _settings.WorkerPort,
            _settings.Language,
            _settings.WorkerDevice,
            _settings.CustomPythonPath,
            _settings.CustomWorkerScriptPath);

        ITtsProvider[] providers =
        [
            new SileroSidecarTtsProvider(_processManager, _cache),
            new SapiTtsProvider(),
            new PiperOnnxTtsProvider()
        ];

        _audioMixer = new AudioMixerService();
        _audioMixer.ApplySettings(_settings);

        _pttController = new PttController();
        _pttController.Configure(_settings);

        _focusService = new WindowFocusService();
        _spellCheckService = new BilingualSpellCheckService();
        _speechCoordinator = new SpeechCoordinatorService(providers, _audioMixer, _pttController, _settings);
        _speechCoordinator.SpeechError += err => Dispatcher.BeginInvoke(() =>
            _trayManager?.ShowBalloon(L("App.SpeechErrorTitle"), err, Forms.ToolTipIcon.Warning));

        _overlayWindow = new OverlayWindow(
            _focusService,
            _spellCheckService,
            phrase => _speechCoordinator.EnqueueSpeak(phrase),
            () => Dispatcher.BeginInvoke(new Action(OpenSettings)));
        _overlayWindow.UpdateMetadata(_settings, _presets, _processManager.CurrentStatus);

        _trayManager = new TrayIconManager(
            onOpenOverlay: () => Dispatcher.BeginInvoke(new Action(ToggleOverlay)),
            onStopSpeech: () => _speechCoordinator.StopAll(),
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
            ToggleOverlay();
        };
        _hotkeyService.StopHotkeyPressed += () =>
        {
            if (_settingsWindow is { IsVisible: true, IsCapturingHotkey: true }) return;
            _speechCoordinator.StopAll();
        };
        _hotkeyService.PresetHotkeyPressed += preset =>
        {
            if (_settingsWindow is { IsVisible: true, IsCapturingHotkey: true }) return;
            if (_overlayWindow is { IsVisible: true })
            {
                _focusService?.RestoreGameWindowFocus();
                _overlayWindow.Hide();
            }
            _speechCoordinator.EnqueueSpeak(preset.Text);
        };

        var (_, _, hotkeyError) = _hotkeyService.ApplyHotkeys(
            _settings.OverlayHotkey,
            _settings.StopSpeechHotkey,
            _presets,
            _settings.GlobalPresetHotkeysEnabled);
        if (!string.IsNullOrEmpty(hotkeyError))
        {
            _trayManager.ShowBalloon(L("App.HotkeysTitle"), hotkeyError, Forms.ToolTipIcon.Warning);
        }

        _processManager.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            _overlayWindow?.UpdateMetadata(_settings, _presets, status);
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
                _trayManager.ShowBalloon(L("App.WorkerTitle"), ex.Message, Forms.ToolTipIcon.Warning);
            }
        }
    }

    private void ToggleOverlay()
    {
        if (_overlayWindow is null) return;

        if (_overlayWindow.IsVisible)
        {
            _focusService?.RestoreGameWindowFocus();
            _overlayWindow.Hide();
        }
        else
        {
            _overlayWindow.UpdateMetadata(_settings, _presets, _processManager!.CurrentStatus);
            _overlayWindow.ShowOverlay();
        }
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
            (updatedSettings, updatedPresets) => ApplyAndPersistSettings(updatedSettings, updatedPresets),
            phrase => _speechCoordinator!.EnqueueSpeak(phrase),
            onUiLanguageChanged: newUiLang =>
            {
                _settings.UiLanguage = newUiLang;
                LocalizationService.Instance.SetLanguage(newUiLang);
                _configStore?.SaveSettings(_settings);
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
        var portOrDeviceChanged =
            updatedSettings.WorkerPort != _settings.WorkerPort ||
            !string.Equals(updatedSettings.WorkerDevice, _settings.WorkerDevice, StringComparison.OrdinalIgnoreCase);

        var uiLangChanged = !string.Equals(
            LocalizationService.NormalizeCode(updatedSettings.UiLanguage),
            LocalizationService.Instance.CurrentLanguage,
            StringComparison.OrdinalIgnoreCase);

        _settings = updatedSettings.Clone();
        _presets = updatedPresets.Select(p => p.Clone()).ToList();

        if (uiLangChanged)
        {
            LocalizationService.Instance.SetLanguage(_settings.UiLanguage);
        }

        _configStore?.SaveSettings(_settings);
        _configStore?.SavePresets(_presets);

        _cache?.UpdateLimits(_settings.CacheMaxItems, (long)_settings.CacheMaxMegabytes * 1024 * 1024);
        _pttController?.Configure(_settings);
        _audioMixer?.ApplySettings(_settings);
        _speechCoordinator?.UpdateSettings(_settings);

        if (_hotkeyService is not null)
        {
            var (_, _, err) = _hotkeyService.ApplyHotkeys(
                _settings.OverlayHotkey,
                _settings.StopSpeechHotkey,
                _presets,
                _settings.GlobalPresetHotkeysEnabled);
            if (!string.IsNullOrEmpty(err))
            {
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

        if (_processManager is not null)
        {
            _overlayWindow?.UpdateMetadata(_settings, _presets, _processManager.CurrentStatus);
            _trayManager?.UpdateState(FormatWorkerStatus(_processManager.CurrentStatus), _settings.MicPassthroughEnabled, _settings.PttEnabled);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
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
