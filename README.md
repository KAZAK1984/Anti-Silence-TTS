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

A lightweight Windows desktop application (**C# / .NET 10 / WPF**) for offline text-to-speech playback into any game's voice chat, Discord, or OBS. Neural speech synthesis runs locally on your GPU (**NVIDIA CUDA**) or CPU via an isolated Python sidecar worker (**Silero Models**).

---

## Features

- **Borderless In-Game Overlay (`Alt + T`):** translucent `Topmost` bar that captures your active game window (`GetForegroundWindow`) and restores focus immediately (`SetForegroundWindow`) upon submitting a phrase or pressing `Esc` — *Borderless Windowed* games never minimize.
- **Global Quick Presets (`Alt + 1..9`):** trigger callouts inside the overlay or **globally mid-game without even opening the overlay** (all bindings are customizable). In the Settings Presets tab, double-click a phrase or click **`▶ Play` / `■ Stop`** to preview or immediately abort speech.
- **Direct Settings Button (`⚙ Menu`):** jump straight into Settings from the overlay header without needing a dedicated hotkey.
- **Emergency Stop (`Alt + X`):** instantly cuts off active speech, clears the queue, and safely releases the Push-to-Talk key.
- **Push-to-Talk (PTT) Automation:** holds and releases your in-game PTT key using WinAPI `SendInput` with hardware scan codes (`KEYEVENTF_SCANCODE`), configurable `PreDelayMs` / `PostDelayMs`, and guaranteed key release (`try/finally` + `ProcessExit`).
- **Virtual Microphone Routing via `VB-CABLE` (`NAudio` WASAPI Shared Mode):** mixes your physical mic (*Mic Passthrough*) with TTS output into `CABLE Input` (`20–40 ms` latency), plus optional headphone playback (*Self-Monitor*) with independent volume sliders.
- **100% Offline Neural TTS (`SileroSidecarTtsProvider`):**
  - **English (`v3_en.pt`):** speakers `en_0`..`en_117`.
  - **Russian (`v5_ru.pt`):** 5 base voices (`aidar`, `eugene`, `baya`, `kseniya`, `xenia`) + 5 SSML prosody profiles (`aidar_bass`, `eugene_fast`, `robot`, `xenia_fast`, `baya_soft`).
  - Built-in `RussianTextNormalizer` (numbers to words, gaming slang, transliteration) and an in-memory LRU cache (`TtsLruCache`) for 0 ms latency on repeated phrases and presets.
- **Bilingual RU + EN Spellcheck Without Autocorrect:** highlights typos with a red wavy underline (supporting gaming callouts and mixed-layout detection) while never altering your text.
- **Interactive `? Help` Spotlight (`F1`):** dims the Settings window with a spotlight cutout around each field, clickable numbered pins, and guided callout cards.
- **Bilingual UI (`EN / RU`):** selected during initial setup in `setup.bat` (also configuring default TTS model and starter presets) and switchable live at any time in Settings.

---

## Requirements

- **Windows 10 / 11** (x64)
- **[Python 3.10 – 3.12](https://www.python.org/downloads/release/python-3119/)** *(used for the isolated `worker/.venv` running PyTorch CUDA; check **Add python.exe to PATH** during installation)*
- **[VB-Audio Virtual Cable](https://vb-audio.com/Cable/)** *(recommended so games receive TTS as a microphone input)*
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** *(required **only** when building from source; prebuilt GitHub Releases bundles do not require installing .NET)*
- **NVIDIA CUDA-capable GPU** *(optional; automatically falls back to CPU if CUDA is unavailable)*

---

## Installation & Quick Start

### Option 1: Prebuilt Release from GitHub Releases (No .NET SDK Required)
1. Download the release archive from the **Releases** tab and extract it.
2. Install [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) (reboot your PC afterward) and set **`CABLE Output`** as your default recording device in Windows Sound settings.
3. Make sure **Python 3.10–3.12** is installed, then double-click **[setup.bat](setup.bat)**:
   - choose your language (`[1] Русский (RU)` or `[2] English (ENG)`);
   - `setup.ps1` automatically detects the prebuilt release (skipping `.NET SDK` checks and compilation), creates `worker/.venv`, installs PyTorch (`cu128`), downloads the selected offline Silero model, saves initial settings/presets, and creates the **`Anti-Silence.lnk`** shortcut.
4. Launch the app using **`Anti-Silence.lnk`**.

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

---

## Automatic Dependency Checks in `setup.bat` / `setup.ps1`

The setup script validates prerequisites before installing and provides guided errors/warnings when anything is missing:
- **Python 3.10–3.12:** if missing (or if only the Windows Store stub exists), setup stops with an explanation of why Python is needed (local Silero GPU worker), a direct download link, and a reminder to check **`Add python.exe to PATH`**.
- **.NET 10+ SDK** *(source builds only)*: if missing during a source build, setup stops with the .NET 10 SDK download link and instructions. Prebuilt releases without `.slnx` skip this check automatically.
- **VB-Audio Virtual Cable:** if not detected, setup prints a clear warning with the download link (`https://vb-audio.com/Cable/`), explains that without it TTS plays only to your headphones (*Self-Monitor*), and lists setup steps (while continuing installation so you don't have to re-run everything after installing the driver).

### Tip: Avoiding Echo
If you use **NVIDIA Broadcast** (or similar noise-cancellation software), select your hardware microphone directly under **Audio & VB-CABLE → Physical Microphone** (rather than NVIDIA Broadcast's virtual mic), and ensure Windows *"Listen to this device"* is disabled to prevent an audio loop through `CABLE Output`.

---

## Default Hotkeys

| Action | Shortcut |
| --- | --- |
| Toggle in-game overlay | `Alt + T` |
| Emergency stop speech & clear queue | `Alt + X` |
| Quick presets (in overlay and globally in-game) | `Alt + 1` .. `Alt + 9` |
| Speak typed phrase / selected preset | `Enter` |
| Close overlay & restore game focus | `Esc` |
| Interactive visual help in Settings | `F1` |

All hotkeys, presets, WASAPI devices, volumes, latency, and Push-to-Talk timings can be configured in Settings (**Right-click tray icon → Settings...** or click **`⚙ Menu`** in the overlay). Pop-out toast notifications appear on startup and when closing Settings to remind you where to find Settings and that closing Settings keeps the app running in the tray; to quit completely, **Right-click the tray icon → Exit**. Run **[reset-settings.bat](reset-settings.bat)** at any time to restore factory defaults.

---

## Project Structure

- `src/GameTtsOverlay.Core/` — configuration models, `ITtsProvider`, `RussianTextNormalizer`, `TtsLruCache`, `LocalizationService`, `JsonConfigStore`.
- `src/GameTtsOverlay.Infrastructure/` — `AudioMixerService` (`NAudio` WASAPI), `PttController` (`SendInput` ScanCode), `GlobalHotkeyService`, `WindowFocusService`, `BilingualSpellCheckService`, `SileroProcessManager` (+ Windows Job Object), TTS providers (`SileroSidecarTtsProvider` + `SapiTtsProvider` and `PiperOnnxTtsProvider` stubs for future expansion).
- `src/GameTtsOverlay.App/` — WPF app (system tray, `OverlayWindow`, `SettingsWindow`, `TrayHintToastWindow`, `Locales/en.json`, `Locales/ru.json`, `appsettings.json`, `presets.json`).
- `worker/` — `silero_worker.py` (stdlib `http.server` + `torch`), `requirements.txt`, offline `.pt` models in `worker/models/`.
- `tests/GameTtsOverlay.Tests/` — unit and integration tests covering text normalization, LRU cache, localization, spellchecking, Win32 `SendInput` struct sizes, WASAPI mixer playback, live GPU WAV synthesis, and zero `python.exe` process leaks.
