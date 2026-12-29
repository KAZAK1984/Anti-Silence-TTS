> **English** | [Русский](README.ru.md)

# Anti-Silence — Offline Gaming TTS Overlay

![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?style=flat-square&logo=windows&logoColor=white)
![.NET 10](https://img.shields.io/badge/C%23-.NET%2010%20%2F%20WPF-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![Python](https://img.shields.io/badge/Python-3.10%E2%80%933.12-3776AB?style=flat-square&logo=python&logoColor=white)
![PyTorch](https://img.shields.io/badge/PyTorch-CUDA%2012.8-EE4C2C?style=flat-square&logo=pytorch&logoColor=white)
![NVIDIA CUDA](https://img.shields.io/badge/GPU-NVIDIA%20CUDA-76B900?style=flat-square&logo=nvidia&logoColor=white)
![Silero TTS](https://img.shields.io/badge/Silero%20TTS-v5__ru%20%2F%20v3__en-0284C7?style=flat-square)
![NAudio](https://img.shields.io/badge/Audio-NAudio%20WASAPI-2563EB?style=flat-square)
![VB-CABLE](https://img.shields.io/badge/Routing-VB--CABLE-0EA5E9?style=flat-square)
![xUnit](https://img.shields.io/badge/Tests-xUnit-475569?style=flat-square)

A lightweight Windows desktop application (**C# / .NET 10 / WPF**) for offline text-to-speech playback into any game's voice chat, Discord, or OBS. Supports three offline speech engines — **Silero GPU/CPU** (best neural quality), **Piper ONNX** (lightweight CPU neural, `0 GB VRAM`), and **Windows SAPI** (built-in OS voices, `0 MB` download, zero Python) — with automatic worker unloading to free VRAM/RAM when switching.

## Features

- **Borderless Two-Column In-Game Overlay (`Alt + T`) with No-Activate Mode:** translucent `Topmost` bar with side-by-side **Quick Phrases** (word-wrapped) and **Recent Phrases** (last 10 custom phrases sorted strictly by recency, deduplicated with `x2..xN` badges, `←`/`→` column switching, and Windows Explorer-style `Ctrl`/`Shift` multi-select playback queue). Enabled by default, **No-Activate mode** (`WS_EX_NOACTIVATE` + temporary `WH_KEYBOARD_LL` while open) keeps Source 2 / SDL games (*Deadlock*, *CS2*) from minimizing on focus loss while preserving native RU/EN layout switching and clean release of held game keys.
- **Smart Inline Ghost-T9 Autocomplete (`Tab`) & Bilingual RU + EN Spellcheck:** gray inline word completions from the 2nd letter with case preservation and proper `ё` (built-in 4,200+ RU/EN/gaming frequency dictionary + automatic learning of frequent words after ≥ 2 uses in `configs/user_vocab.json`, which also whitelists learned slang from red spellcheck underlines). Pressing `Tab` (rebindable) inserts the word with a trailing space, or switches overlay columns when no suggestion is active.
- **Global Quick Presets (`Alt + 1..9`) & Side Mouse Buttons (`Mouse4` / `Mouse5` / `Mouse3`):** trigger callouts inside the overlay or **globally mid-game without even opening the overlay** (bind any keyboard shortcut or mouse side buttons for hotkeys and PTT). In the Settings Presets tab, double-click a phrase or click **`▶ Play` / `■ Stop`** to preview or immediately abort speech.
- **Direct Settings Button (`⚙ Menu`):** jump straight into Settings from the overlay header without needing a dedicated hotkey.
- **Emergency Stop (`Alt + X`):** instantly cuts off active speech, clears the queue, and safely releases the Push-to-Talk key.
- **Push-to-Talk (PTT) Automation:** holds and releases your in-game PTT key or mouse side button using WinAPI `SendInput` with proper hardware & extended scan codes (`Insert`, `Delete`, arrows, `Mouse4`/`Mouse5`), configurable `PreDelayMs` / `PostDelayMs`, conflict protection against self-looping single-key hotkeys, and guaranteed key release (`try/finally` + `ProcessExit`).
- **Virtual Microphone Routing via `VB-CABLE` (`NAudio` WASAPI Shared Mode + Auto Hot-Swap):** mixes your physical mic (*Mic Passthrough*) with TTS output into `CABLE Input` (`20–40 ms` latency), plus optional headphone playback (*Self-Monitor*) with independent volume sliders, automatic default-mic warning if Windows isn't set to `CABLE Output`, and **automatic WASAPI hot-swap reconnection** (`IMMNotificationClient`) when headsets or microphones are plugged/unplugged mid-session.
- **Three 100% Offline TTS Engines & In-App Model Manager:**
  - **Silero GPU/CPU Sidecar (`SileroSidecarTtsProvider`):** best neural quality (`v5_ru.pt` with 5 base voices + 5 SSML prosody profiles; `v3_en.pt` `en_0`..`en_117`), `~1–1.5 GB VRAM` on GPU, `~2.5 GB` disk.
  - **Piper ONNX CPU Sidecar (`PiperOnnxTtsProvider`):** lightweight CPU neural VITS voices (`0 GB VRAM`, `~150–250 MB RAM`, `~115 MB` disk including `~63 MB` per voice — 4 RU voices: `dmitri`, `irina`, `ruslan`, `denis`; 3 EN voices: `lessac`, `ryan`, `alan`). Runs in a separate `worker/piper_worker.py` without importing `torch`.
  - **Windows SAPI (`SapiTtsProvider`):** instant `<50 ms` built-in Windows voices (`System.Speech`, `0 MB` download, `0 GB VRAM`, zero Python required).
  - **Opt-In Model Manager & Exclusive Worker Lifecycle:** models are downloaded only when requested (in the interactive setup console or right inside Settings with Download/Delete buttons and optional pip package cleanup). Switching providers stops idle Python workers immediately so VRAM/RAM are never wasted.
  - Built-in `RussianTextNormalizer` + offline **`pymorphy3`** morphology in `worker/ru_morphology.py`: gender & case numeral agreement (`2 лопаты → две лопаты`, `у 2 лопат → у двух лопат`), unambiguous `ё` restoration, glued letter-digit splitting & Russian consonant-only acronym expansion (`пд2 → пэдэ два`, `кс2 → каэс два`, `дс → дээс`, `ммр → эмэмэр`), transliteration, and an in-memory LRU cache (`TtsLruCache`) for `0 ms` latency on repeated phrases.
- **Usage Stats, System Info, Auto-Start, Logs & Dual-Mode Reset:** dedicated **Stats & Reset** tab displaying usage counters (`configs/stats.json`), active mode (*Dev* vs *Standalone Release*), RAM cache size, **Start with Windows** checkbox (OFF by default, per-user `HKCU\...\Run` without Admin rights), `configs/` folder, clickable `logs/anti-silence.log`, **Soft Reset**, and **Full Reset**.
- **Bilingual UI (`EN / RU`) & Opt-In First-Run Console:** on first launch (`firstRunCompleted: false`), `GameTtsOverlay.exe` automatically opens the interactive setup console to choose your language and **opt into** downloading Silero and/or Piper (with exact disk/RAM/VRAM cost & benefit shown), or proceed immediately with **Windows SAPI** (`0 MB`, no Python required). Language can also be switched live at any time in Settings.

## Requirements

- **Windows 10 / 11** (x64)
- **[Python 3.10 – 3.12](https://www.python.org/downloads/release/python-3119/)** *(optional — required only if you opt into **Silero** or **Piper ONNX**; **Windows SAPI** runs with zero Python! Check **Add python.exe to PATH** during installation)*
- **[VB-Audio Virtual Cable](https://vb-audio.com/Cable/)** *(recommended so games receive TTS as a microphone input)*
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** *(required **only** when building from source; prebuilt GitHub Releases bundles do not require installing .NET)*
- **NVIDIA CUDA-capable GPU** *(optional; automatically falls back to CPU if CUDA is unavailable)*

## Installation & Quick Start

### Option 1: Prebuilt Release from GitHub Releases (No .NET SDK Required)
1. Download the release archive from the **Releases** tab and extract it.
2. Install [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) (reboot your PC afterward) and set **`CABLE Output`** as your default recording device in Windows Sound settings.
3. Make sure **Python 3.10–3.12** is installed, then launch **`GameTtsOverlay.exe`** directly (or double-click **[setup.bat](setup.bat)**):
   - on first launch, the interactive setup console opens automatically so you can choose your language (`[1] Русский (RU)` or `[2] English (ENG)`);
   - `setup.ps1` detects Standalone Release mode (skipping `.NET SDK` checks and compilation), creates `worker/.venv`, installs PyTorch (`cu128`), `numpy`, `scipy`, and `pymorphy3`, downloads the selected offline Silero model, saves initial settings/presets (`configs/appsettings.json` with `firstRunCompleted: true`), and creates the **`Anti-Silence.lnk`** shortcut.
4. Afterward, launch the app anytime via **`GameTtsOverlay.exe`** or **`Anti-Silence.lnk`**.

### Option 2: Build from Source (For Developers)
1. Clone the repository or download the source ZIP.
2. Install [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (or newer), [Python 3.10–3.12](https://www.python.org/downloads/release/python-3119/), and [VB-Audio Virtual Cable](https://vb-audio.com/Cable/).
3. Set **`CABLE Output`** as your default recording microphone in Windows Sound settings.
4. Double-click **[setup.bat](setup.bat)** (or run `.\setup.ps1` in PowerShell) and choose `RU` or `ENG`. The script builds the `Release` configuration, sets up the Python worker, and creates **`Anti-Silence.lnk`**.
   > To download both English and Russian models at once:
   > ```powershell
   > .\setup.ps1 -Language en -IncludeRussian
   > ```
5. Launch **`Anti-Silence.lnk`**. The app stays minimized in the system tray.

## Automatic Dependency Checks in `setup.bat` / `setup.ps1`

The setup script validates prerequisites before installing and provides guided errors/warnings when anything is missing:
- **Python 3.10–3.12:** if missing (or if only the Windows Store stub exists), setup stops with an explanation of why Python is needed (local Silero GPU worker), a direct download link, and a reminder to check **`Add python.exe to PATH`**.
- **.NET 10+ SDK** *(source builds only)*: if missing during a source build, setup stops with the .NET 10 SDK download link and instructions. Prebuilt releases without `.slnx` skip this check automatically.
- **VB-Audio Virtual Cable:** if not detected, setup prints a clear warning with the download link (`https://vb-audio.com/Cable/`), explains that without it TTS plays only to your headphones (*Self-Monitor*), and lists setup steps (while continuing installation so you don't have to re-run everything after installing the driver).

### Tip: Avoiding Echo
If you use **NVIDIA Broadcast** (or similar noise-cancellation software), select your hardware microphone directly under **Audio & VB-CABLE → Physical Microphone** (rather than NVIDIA Broadcast's virtual mic), and ensure Windows *"Listen to this device"* is disabled to prevent an audio loop through `CABLE Output`.

## Default Hotkeys

| Action | Shortcut |
| --- | --- |
| Toggle in-game overlay | `Alt + T` |
| Emergency stop speech & clear queue | `Alt + X` |
| Quick presets (in overlay and globally in-game) | `Alt + 1` .. `Alt + 9` |
| Accept Ghost-T9 suggestion / switch overlay columns | `Tab` |
| Switch between Quick Phrases & Recent Phrases | `←` / `→` *(or `Alt + ←/→` while typing)* |
| Multi-select playback queue in Recent Phrases | `Ctrl` / `Shift + Click` or `Shift + ↑/↓` |
| Speak typed phrase / selected preset / selected queue | `Enter` |
| Close overlay | `Esc` |
| Interactive visual help in Settings | `F1` |

All hotkeys, presets, Ghost-T9, No-Activate mode, WASAPI devices, volumes, latency, and Push-to-Talk timings can be configured in Settings (**Right-click tray icon → Settings...** or click **`⚙ Menu`** in the overlay). Pop-out toast notifications appear on startup and when closing Settings to remind you where to find Settings and that closing Settings keeps the app running in the tray; to quit completely, **Right-click the tray icon → Exit**. Use the **Stats & Reset** tab in Settings at any time for a **Soft Reset** (controls, presets & history, keeping language, stats & learned vocabulary) or **Full Reset**.

## Project Structure

- `src/GameTtsOverlay.Core/` — configuration models, `ITtsProvider`, `RussianTextNormalizer`, `SmartAutocompleteService` (+ embedded `ru_en_freq.txt`), `UserVocabularyService`, `PhraseHistoryService`, `HistoryMultiSelectModel`, `TtsLruCache`, `LocalizationService`, `JsonConfigStore`, `StatsTrackerService`, `FileAppLogger`.
- `src/GameTtsOverlay.Infrastructure/` — `AudioMixerService` (`NAudio` WASAPI + `IMMNotificationClient` hot-swap + default mic check), `StartupManagerService` (`HKCU\...\Run` auto-start), `PttController` (`SendInput` extended ScanCode + Mouse), `GlobalHotkeyService` (`RegisterHotKey` + `WH_MOUSE_LL`), `OverlayKeyboardHookService` (`WH_KEYBOARD_LL` for No-Activate mode), `WindowFocusService`, `BilingualSpellCheckService`, `SileroProcessManager`, `PiperProcessManager`, `TtsModelManager`, and all three live TTS providers (`SileroSidecarTtsProvider`, `PiperOnnxTtsProvider`, `SapiTtsProvider`).
- `src/GameTtsOverlay.App/` — WPF app (system tray, `FirstRunBootstrapper`, `OverlayWindow` with No-Activate & Ghost-T9, `SettingsWindow` with built-in Model Manager, `TrayHintToastWindow`, `Locales/en.json`, `Locales/ru.json`, `configs/*.json`, `logs/anti-silence.log`).
- `worker/` — `silero_worker.py` (GPU/CPU PyTorch sidecar), `piper_worker.py` (CPU-only `piper-tts` sidecar, 0 VRAM), `ru_morphology.py` (`pymorphy3`), `requirements.txt`, offline models in `worker/models/` and `worker/models/piper/`.
- `tests/GameTtsOverlay.Tests/` — unit and live integration tests covering text normalization & consonant acronyms, Ghost-T9 autocomplete & user vocabulary learning, phrase history & Explorer multi-select, LRU cache, localization parity, spellchecking, Win32 `SendInput` extended scan codes & mouse packets, WASAPI hot-swap & playback, `TtsModelManager`, `StartupManagerService`, live **Windows SAPI**, **Piper ONNX**, and **Silero GPU** WAV synthesis, and zero `python.exe` process leaks.
