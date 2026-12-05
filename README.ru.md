> [English](README.md) | **Русский**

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

Лёгкое десктопное приложение под Windows (**C# / .NET 10 / WPF**) для офлайн-озвучки текста в голосовой чат любых игр, Discord или OBS. Нейросетевой синтез речи выполняется локально на видеокарте (**NVIDIA CUDA**) или CPU через изолированный Python-воркер (**Silero Models**).

---

## Возможности

- **Игровой оверлей поверх окон (`Alt + T`):** полупрозрачное `Topmost`-окно без рамки с мгновенным возвратом фокуса в игру (`SetForegroundWindow`) после отправки фразы или нажатия `Esc`. Игры в режиме *Borderless Windowed* не сворачиваются.
- **Быстрые фразы с глобальными хоткеями (`Alt + 1..9`):** можно вызывать как из оверлея, так и напрямую во время игры **без открытия оверлея** (все бинды настраиваются). Во вкладке «Пресеты» любую фразу можно прослушать двойным кликом или кнопкой **`▶ Озвучить` / `■ Стоп`** (повторное нажатие аварийно прерывает речь).
- **Кнопка входа в меню из оверлея (`⚙ Меню`):** мгновенный переход в окно настроек без лишних хоткеев.
- **Экстренная остановка речи (`Alt + X`):** моментально обрывает озвучку, очищает очередь и гарантированно отпускает кнопку рации.
- **Авто-рация (Push-to-Talk):** эмуляция зажатия клавиши PTT через WinAPI `SendInput` (аппаратные скан-коды `KEYEVENTF_SCANCODE`) с настраиваемыми задержками `PreDelayMs` / `PostDelayMs` и защитой от залипания.
- **Аудио-маршрутизация через `VB-CABLE` (`NAudio` WASAPI Shared Mode):** смешивает ваш физический микрофон (*Mic Passthrough*) и поток TTS в `CABLE Input` (`20–40 мс`) + отдельная самопрослушка в наушники (*Self-Monitor*) с независимыми ползунками громкости.
- **100% офлайн TTS на GPU (`SileroSidecarTtsProvider`):**
  - **Русский (`v5_ru.pt`):** 5 базовых голосов (`aidar`, `eugene`, `baya`, `kseniya`, `xenia`) + 5 SSML-профилей (`aidar_bass`, `eugene_fast`, `robot`, `xenia_fast`, `baya_soft`).
  - **Английский (`v3_en.pt`):** `en_0`..`en_117`.
  - Встроенный нормализатор текста (`RussianTextNormalizer`: числа в слова, игровой сленг `mid → мид`, `gg → гэгэ`, транслитерация) и in-memory LRU-кэш для нулевой задержки на повторных фразах.
- **Двуязычная проверка орфографии (RU + EN) без автоисправлений:** подчёркивает опечатки красной волнистой линией (учитывает игровой сленг и смешанную раскладку), не изменяя введённый текст.
- **Интерактивный режим `? Help` (`F1`):** затемняет окно настроек с подсветкой каждого поля, нумерованными кликабельными пинами и подробными подсказками.
- **Двуязычный интерфейс (`RU / EN`):** выбирается при установке в `setup.bat` (и влияет на начальные быстрые фразы и модель) и переключается на лету в окне настроек.

---

## Требования

- **Windows 10 / 11** (x64)
- **[Python 3.10 – 3.12](https://www.python.org/downloads/release/python-3119/)** *(для изолированного `worker/.venv` с PyTorch CUDA; при установке отметьте **Add python.exe to PATH**)*
- **[VB-Audio Virtual Cable](https://vb-audio.com/Cable/)** *(рекомендуется, чтобы игры слышали озвучку как микрофон)*
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** *(нужен **только** при сборке из исходников; для готовой сборки из GitHub Releases устанавливать .NET не нужно)*
- Видеокарта **NVIDIA с поддержкой CUDA** *(опционально; если CUDA недоступна, воркер автоматически переключится на CPU)*

---

## Установка и запуск

### Вариант 1: Готовая сборка из GitHub Releases (без установки .NET)
1. Скачайте архив с релизом во вкладке **Releases** и распакуйте его в удобную папку.
2. Установите [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) (после установки перезагрузите ПК) и в **Параметрах звука Windows** выберите **`CABLE Output`** устройством записи (микрофоном) по умолчанию.
3. Убедитесь, что установлен **Python 3.10–3.12**, и запустите **[setup.bat](setup.bat)** двойным кликом:
   - выберите язык (`[1] Русский (RU)` или `[2] English (ENG)`);
   - `setup.ps1` автоматически определит готовую сборку (пропустит проверку `.NET SDK` и компиляцию), создаст `worker/.venv`, установит PyTorch (`cu128`), скачает выбранную офлайн-модель Silero, сохранит начальные настройки и создаст ярлык **`Anti-Silence.lnk`**.
4. Запустите приложение через созданный ярлык **`Anti-Silence.lnk`**.

### Вариант 2: Сборка из исходников (для разработчиков)
1. Клонируйте репозиторий или скачайте ZIP с кодом.
2. Установите [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (или выше), [Python 3.10–3.12](https://www.python.org/downloads/release/python-3119/) и [VB-Audio Virtual Cable](https://vb-audio.com/Cable/).
3. В **Параметрах звука Windows** выберите **`CABLE Output`** микрофоном по умолчанию.
4. Запустите **[setup.bat](setup.bat)** двойным кликом (или `.\setup.ps1` в PowerShell) и выберите язык (`RU` или `ENG`). Скрипт соберёт решение в конфигурации `Release`, настроит Python-воркер и создаст ярлык **`Anti-Silence.lnk`**.
   > Чтобы загрузить сразу обе модели (русскую и английскую), запустите:
   > ```powershell
   > .\setup.ps1 -Language ru -IncludeEnglish
   > ```
5. Запустите приложение через **`Anti-Silence.lnk`**. Программа свернётся в системный трей.

---

## Автопроверка зависимостей в `setup.bat` / `setup.ps1`

Скрипт настройки сам проверяет всё необходимое для работы перед установкой:
- **Python 3.10–3.12:** если Python не найден (или установлена только системная заглушка Windows Store), скрипт остановится с ошибкой, объяснит, зачем нужен Python (нейросетевой воркер Silero на GPU), даст прямую ссылку на скачивание и напомнит про галочку **`Add python.exe to PATH`**.
- **.NET 10+ SDK** *(при сборке из исходников)*: если SDK не найден, скрипт остановится и выведет ссылку на установщик .NET 10 SDK и инструкцию. В готовой сборке без `.slnx` эта проверка пропускается автоматически.
- **VB-Audio Virtual Cable:** если виртуальный аудиокабель не обнаружен, скрипт выведет предупреждение со ссылкой (`https://vb-audio.com/Cable/`), объяснит, что без него озвучка будет работать только в наушники (*Self-Monitor*), и покажет пошаговую инструкцию установки и выбора `CABLE Output` (при этом сборка и установка моделей продолжатся без необходимости всё переустанавливать).

### Совет по предотвращению эха
Если у вас установлен **NVIDIA Broadcast** (или подобный шумоподавитель), в настройках **«Аудио и VB-CABLE»** выберите в поле *«Физический микрофон»* непосредственно ваш аппаратный микрофон (а не виртуальный микрофон NVIDIA Broadcast), либо отключите в Windows галочку *«Прослушать с данного устройства»*, чтобы избежать звуковой петли через `CABLE Output`.

---

## Горячие клавиши по умолчанию

| Действие | Клавиша |
| --- | --- |
| Открыть / скрыть игровой оверлей | `Alt + T` |
| Экстренная остановка речи и очистка очереди | `Alt + X` |
| Быстрые фразы (в оверлее и глобально в игре) | `Alt + 1` .. `Alt + 9` |
| Озвучить введённую фразу / выбранный пресет | `Enter` |
| Закрыть оверлей и вернуть фокус игре | `Esc` |
| Интерактивная справка в окне настроек | `F1` |

Все горячие клавиши, пресеты, устройства WASAPI, громкости, задержка и параметры Push-to-Talk настраиваются в окне настроек (**ПКМ по иконке в трее → Настройки...** или кнопка **`⚙ Меню`** в оверлее). При запуске программы и при закрытии настроек появляются всплывающие подсказки у трея; закрытие окна настроек сворачивает программу в трей, а для полного выхода нажмите **ПКМ по иконке в трее → Выход**. Для сброса всех настроек и пресетов к заводским запустите **[reset-settings.bat](reset-settings.bat)**.

---

## Структура проекта

- `src/GameTtsOverlay.Core/` — модели конфигурации, `ITtsProvider`, `RussianTextNormalizer`, `TtsLruCache`, `LocalizationService`, `JsonConfigStore`.
- `src/GameTtsOverlay.Infrastructure/` — `AudioMixerService` (`NAudio` WASAPI), `PttController` (`SendInput` ScanCode), `GlobalHotkeyService`, `WindowFocusService`, `BilingualSpellCheckService`, `SileroProcessManager` (+ Windows Job Object), провайдеры TTS (`SileroSidecarTtsProvider` и заглушки `SapiTtsProvider`, `PiperOnnxTtsProvider` для будущей реализации).
- `src/GameTtsOverlay.App/` — WPF-приложение (трей, `OverlayWindow`, `SettingsWindow`, `TrayHintToastWindow`, `Locales/ru.json`, `Locales/en.json`, `appsettings.json`, `presets.json`).
- `worker/` — `silero_worker.py` (stdlib `http.server` + `torch`), `requirements.txt`, локальные модели в `worker/models/`.
- `tests/GameTtsOverlay.Tests/` — unit- и интеграционные тесты (нормализатор, LRU-кэш, локализация, орфография, `SendInput`-структуры, аудио-микшер, реальный синтез на GPU и проверка отсутствия утечек `python.exe`).
