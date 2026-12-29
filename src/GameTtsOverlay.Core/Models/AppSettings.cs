namespace GameTtsOverlay.Core.Models;

/// <summary>
/// Persistent application settings stored in appsettings.json.
/// </summary>
public sealed class AppSettings
{
    // First-run setup flag, UI Language ("ru" or "en") & OS integration
    public bool FirstRunCompleted { get; set; }
    public string UiLanguage { get; set; } = "ru";
    public bool StartWithWindows { get; set; }

    // TTS Provider & Sidecar Workers (Silero / Piper / SAPI)
    public TtsProviderKind Provider { get; set; } = TtsProviderKind.SileroSidecar;
    public string Language { get; set; } = "ru";
    public string Speaker { get; set; } = "aidar";
    public int SampleRate { get; set; } = 48000;
    public int WorkerPort { get; set; } = 5057;
    public int PiperWorkerPort { get; set; } = 5058;
    public string WorkerDevice { get; set; } = "auto";
    public string? CustomPythonPath { get; set; }
    public string? CustomWorkerScriptPath { get; set; }
    public bool NormalizeText { get; set; } = true;

    // LRU Cache
    public int CacheMaxItems { get; set; } = 128;
    public int CacheMaxMegabytes { get; set; } = 64;

    // Global Hotkeys & Overlay state
    public HotkeyBinding OverlayHotkey { get; set; } = new('T', alt: true);
    public HotkeyBinding StopSpeechHotkey { get; set; } = new('X', alt: true);
    public bool GlobalPresetHotkeysEnabled { get; set; } = true;
    public bool OverlayNoActivateMode { get; set; } = true;
    public bool AutocompleteEnabled { get; set; } = true;
    public int AutocompleteAcceptVirtualKey { get; set; } = 0x09; // Tab
    public OverlayColumn LastOverlayColumn { get; set; } = OverlayColumn.Presets;

    // Push-to-Talk
    public bool PttEnabled { get; set; }
    public int PttVirtualKey { get; set; } = 0x56; // V
    public int PttPreDelayMs { get; set; } = 80;
    public int PttPostDelayMs { get; set; } = 200;

    // Audio Routing (NAudio WASAPI)
    public string? PhysicalMicDeviceId { get; set; }
    public string? VirtualCableDeviceId { get; set; }
    public string? MonitorDeviceId { get; set; }
    public bool MicPassthroughEnabled { get; set; } = true;
    public bool SelfMonitorEnabled { get; set; } = true;
    public float MicVolume { get; set; } = 1.0f;
    public float TtsCableVolume { get; set; } = 1.0f;
    public float SelfMonitorVolume { get; set; } = 0.6f;
    public int WasapiLatencyMs { get; set; } = 30;

    public AppSettings Clone() => new()
    {
        FirstRunCompleted = FirstRunCompleted,
        UiLanguage = UiLanguage,
        StartWithWindows = StartWithWindows,
        Provider = Provider,
        Language = Language,
        Speaker = Speaker,
        SampleRate = SampleRate,
        WorkerPort = WorkerPort,
        PiperWorkerPort = PiperWorkerPort,
        WorkerDevice = WorkerDevice,
        CustomPythonPath = CustomPythonPath,
        CustomWorkerScriptPath = CustomWorkerScriptPath,
        NormalizeText = NormalizeText,
        CacheMaxItems = CacheMaxItems,
        CacheMaxMegabytes = CacheMaxMegabytes,
        OverlayHotkey = OverlayHotkey.Clone(),
        StopSpeechHotkey = StopSpeechHotkey.Clone(),
        GlobalPresetHotkeysEnabled = GlobalPresetHotkeysEnabled,
        OverlayNoActivateMode = OverlayNoActivateMode,
        AutocompleteEnabled = AutocompleteEnabled,
        AutocompleteAcceptVirtualKey = AutocompleteAcceptVirtualKey,
        LastOverlayColumn = LastOverlayColumn,
        PttEnabled = PttEnabled,
        PttVirtualKey = PttVirtualKey,
        PttPreDelayMs = PttPreDelayMs,
        PttPostDelayMs = PttPostDelayMs,
        PhysicalMicDeviceId = PhysicalMicDeviceId,
        VirtualCableDeviceId = VirtualCableDeviceId,
        MonitorDeviceId = MonitorDeviceId,
        MicPassthroughEnabled = MicPassthroughEnabled,
        SelfMonitorEnabled = SelfMonitorEnabled,
        MicVolume = MicVolume,
        TtsCableVolume = TtsCableVolume,
        SelfMonitorVolume = SelfMonitorVolume,
        WasapiLatencyMs = WasapiLatencyMs
    };
}
