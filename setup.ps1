[CmdletBinding()]
param(
    [ValidateSet("", "ru", "en")]
    [string]$Language = "",
    [switch]$InstallSilero,
    [switch]$InstallPiper,
    [switch]$IncludeEnglish,
    [switch]$IncludeRussian,
    [switch]$SkipBuild,
    [switch]$ResetPresets,
    [switch]$FromAppFirstRun,
    [string]$TargetOutputDir = ""
)

$ErrorActionPreference = "Stop"

$isInteractive = [Environment]::UserInteractive -and -not [Console]::IsInputRedirected

if ([string]::IsNullOrWhiteSpace($Language)) {
    if ($isInteractive) {
        Write-Host ""
        Write-Host "Choose language / Выберите язык:" -ForegroundColor Cyan
        Write-Host "  [1] Русский (RU)"
        Write-Host "  [2] English (ENG)"
        $choice = Read-Host "Enter 1 or 2 [default: 1]"
        if ($choice -match '^(2|en|eng|english)$') {
            $Language = "en"
        }
        else {
            $Language = "ru"
        }
    }
    else {
        $Language = "ru"
    }
}

$isEn = ($Language -eq "en")

function T {
    param([string]$Ru, [string]$En)
    if ($isEn) { return $En }
    return $Ru
}

function Write-Step {
    param([string]$Message)
    Write-Host "`n==> $Message" -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host "[OK] $Message" -ForegroundColor Green
}

function Write-Warn {
    param([string]$Message)
    Write-Host "[WARN] $Message" -ForegroundColor Yellow
}

function Read-YesNo {
    param(
        [string]$Prompt,
        [bool]$DefaultYes = $false
    )
    $hint = if ($DefaultYes) { "[Y/n]" } else { "[y/N]" }
    $ans = Read-Host "$Prompt $hint"
    if ([string]::IsNullOrWhiteSpace($ans)) {
        return $DefaultYes
    }
    return ($ans.Trim() -match '^(y|yes|д|да|1)$')
}

function Fail-WithGuide {
    param(
        [string]$Title,
        [string]$Why,
        [string]$Url,
        [string[]]$Steps
    )
    Write-Host "`n[ERROR] $Title" -ForegroundColor Red
    Write-Host "  $(T 'Зачем это нужно:' 'Why this is needed:') $Why" -ForegroundColor Gray
    Write-Host "  $(T 'Ссылка для скачивания:' 'Download link:') $Url" -ForegroundColor Cyan
    Write-Host "  $(T 'Что нужно сделать:' 'What to do:')" -ForegroundColor Yellow
    foreach ($step in $Steps) {
        Write-Host "    $step" -ForegroundColor Yellow
    }
    if ($FromAppFirstRun -and $isInteractive) {
        Write-Host ""
        [void](Read-Host (T "Нажмите Enter для закрытия окна" "Press Enter to close"))
    }
    exit 1
}

function Save-Utf8Json {
    param(
        [object]$Data,
        [string]$Path,
        [int]$Depth = 6
    )
    $rawJson = $Data | ConvertTo-Json -Depth $Depth
    $readableJson = [regex]::Replace($rawJson, '\\u([0-9a-fA-F]{4})', {
        param($m)
        [char][Convert]::ToInt32($m.Groups[1].Value, 16)
    })
    [System.IO.File]::WriteAllText($Path, $readableJson, (New-Object System.Text.UTF8Encoding($false)))
}

function Get-DefaultPresetsData {
    param([bool]$English)

    if ($English) {
        $phrases = @(
            @{ id = "p1"; text = "Enemy on mid"; vk = 49 },
            @{ id = "p2"; text = "Pushing site B"; vk = 50 },
            @{ id = "p3"; text = "Need backup"; vk = 51 },
            @{ id = "p4"; text = "Saving"; vk = 52 },
            @{ id = "p5"; text = "Info on the last one?"; vk = 53 },
            @{ id = "p6"; text = "Reloading, cover me"; vk = 54 },
            @{ id = "p7"; text = "Smoke out"; vk = 55 },
            @{ id = "p8"; text = "Nice shot!"; vk = 56 },
            @{ id = "p9"; text = "GG WP"; vk = 57 }
        )
    }
    else {
        $phrases = @(
            @{ id = "p1"; text = "Враг на миду"; vk = 49 },
            @{ id = "p2"; text = "Пушим точку Б"; vk = 50 },
            @{ id = "p3"; text = "Нужна помощь"; vk = 51 },
            @{ id = "p4"; text = "Ухожу на сейв"; vk = 52 },
            @{ id = "p5"; text = "Инфа по последнему?"; vk = 53 },
            @{ id = "p6"; text = "Перезаряжаюсь, прикрой"; vk = 54 },
            @{ id = "p7"; text = "Смок кинул"; vk = 55 },
            @{ id = "p8"; text = "Красава, хорош!"; vk = 56 },
            @{ id = "p9"; text = "Гэгэ вэпэ"; vk = 57 }
        )
    }

    $result = @()
    foreach ($p in $phrases) {
        $result += [ordered]@{
            id     = $p.id
            title  = $p.text
            text   = $p.text
            hotkey = [ordered]@{
                alt        = $true
                ctrl       = $false
                shift      = $false
                win        = $false
                virtualKey = $p.vk
            }
        }
    }
    return ,$result
}

function Test-IsUntouchedDefaultPresets {
    param([string]$PresetsFilePath)

    if (-not (Test-Path $PresetsFilePath)) {
        return $true
    }

    try {
        $existing = Get-Content -Path $PresetsFilePath -Raw -Encoding UTF8 | ConvertFrom-Json
        if (-not $existing -or $existing.Count -ne 9) {
            return $false
        }

        $ruTexts = (Get-DefaultPresetsData -English $false) | ForEach-Object { $_.text }
        $enTexts = (Get-DefaultPresetsData -English $true) | ForEach-Object { $_.text }
        $curTexts = $existing | ForEach-Object { $_.text }

        return (($curTexts -join "|") -eq ($ruTexts -join "|")) -or (($curTexts -join "|") -eq ($enTexts -join "|"))
    }
    catch {
        return $true
    }
}

function Find-SupportedPython {
    $candidates = New-Object System.Collections.Generic.List[string]

    foreach ($cmdName in @("python", "python3")) {
        $cmd = Get-Command $cmdName -ErrorAction SilentlyContinue
        if ($cmd -and $cmd.Source -and ($cmd.Source -notlike "*\WindowsApps\*")) {
            $candidates.Add($cmd.Source)
        }
    }

    $localPythonDirs = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Python\Python312\python.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Python\Python311\python.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Python\Python310\python.exe"),
        "C:\Python312\python.exe",
        "C:\Python311\python.exe",
        "C:\Python310\python.exe"
    )
    foreach ($path in $localPythonDirs) {
        if (Test-Path $path) {
            $candidates.Add($path)
        }
    }

    foreach ($exe in ($candidates | Select-Object -Unique)) {
        try {
            $ver = & $exe -c "import sys; print(f'{sys.version_info.major}.{sys.version_info.minor}.{sys.version_info.micro}')" 2>$null
            if ($LASTEXITCODE -eq 0 -and $ver -match '^3\.(10|11|12)\.\d+$') {
                return @{
                    Executable = $exe
                    Version    = $ver.Trim()
                }
            }
        }
        catch {
        }
    }

    $pyCmd = Get-Command "py" -ErrorAction SilentlyContinue
    if ($pyCmd) {
        foreach ($tag in @("-3.12", "-3.11", "-3.10")) {
            try {
                $exe = & py $tag -c "import sys; print(sys.executable)" 2>$null
                if ($LASTEXITCODE -eq 0 -and $exe -and (Test-Path $exe.Trim())) {
                    $ver = & $exe.Trim() -c "import sys; print(f'{sys.version_info.major}.{sys.version_info.minor}.{sys.version_info.micro}')" 2>$null
                    return @{
                        Executable = $exe.Trim()
                        Version    = $ver.Trim()
                    }
                }
            }
            catch {
            }
        }
    }

    return $null
}

function Download-FileWithProgress {
    param(
        [string]$Url,
        [string]$Destination
    )
    $tmp = "$Destination.download"
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $Url -OutFile $tmp -UseBasicParsing
    Move-Item -Path $tmp -Destination $Destination -Force
}

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$workerDir = Join-Path $repoRoot "worker"
$venvDir = Join-Path $workerDir ".venv"
$venvPython = Join-Path $venvDir "Scripts\python.exe"
$modelsDir = Join-Path $workerDir "models"
$piperModelsDir = Join-Path $modelsDir "piper"
$solutionPath = Join-Path $repoRoot "Anti-Silence.slnx"
$prebuiltCandidates = @(
    (Join-Path $repoRoot "GameTtsOverlay.exe"),
    (Join-Path $repoRoot "app\GameTtsOverlay.exe")
)
$prebuiltExe = $prebuiltCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
$isSourceRepo = Test-Path $solutionPath
$checkDotNetSdk = $isSourceRepo -and (-not $prebuiltExe)
$needsBuild = $isSourceRepo -and (-not $SkipBuild) -and (-not $FromAppFirstRun) -and (-not $prebuiltExe)
$modeLabel = if ($isSourceRepo) {
    T "Dev-версия (найден Anti-Silence.slnx)" "Dev mode (Anti-Silence.slnx detected)"
}
else {
    T "Автономный релиз (без .NET SDK)" "Standalone Release (no .NET SDK required)"
}

Write-Host "=====================================================" -ForegroundColor Magenta
Write-Host " Anti-Silence: $(T 'Настройка Offline Gaming TTS Overlay' 'Offline Gaming TTS Overlay Setup')" -ForegroundColor Magenta
Write-Host " $(T 'Режим' 'Mode'): $modeLabel" -ForegroundColor Magenta
Write-Host " $(T 'Выбранный язык' 'Selected language'): $($Language.ToUpperInvariant())" -ForegroundColor Magenta
Write-Host "=====================================================" -ForegroundColor Magenta

# 0. Opt-in TTS engine selection (cost & benefit clearly shown)
$wantSilero = [bool]$InstallSilero
$wantPiper = [bool]$InstallPiper

if ($isInteractive -and (-not $InstallSilero) -and (-not $InstallPiper)) {
    Write-Step (T "Выбор движков озвучки (TTS) — скачивание только по вашему желанию" "Choose TTS Engines — opt-in downloads only")
    Write-Host ""
    Write-Host "  [Windows SAPI]  $(T 'ВСЕГДА ДОСТУПЕН: 0 МБ диск | ~20 МБ ОЗУ | 0 VRAM | без Python' 'ALWAYS READY: 0 MB disk | ~20 MB RAM | 0 VRAM | zero Python')" -ForegroundColor Green
    Write-Host "                  $(T 'Выхлоп: мгновенный старт (<50 мс), базовый системный голос Windows.' 'Result: instant startup (<50 ms), basic built-in Windows voice.')" -ForegroundColor Gray
    Write-Host ""
    Write-Host "  [Silero GPU]    $(T 'Расход: ~2.5 ГБ диск (PyTorch CUDA + модель) | ~1–1.5 ГБ VRAM + ~500 МБ ОЗУ' 'Cost: ~2.5 GB disk (PyTorch CUDA + model) | ~1–1.5 GB VRAM + ~500 MB RAM')" -ForegroundColor Yellow
    Write-Host "                  $(T 'Выхлоп: максимальное качество речи, живая интонация, 10 профилей (20–60 мс на GPU).' 'Result: best neural voice quality, natural intonation, 10 profiles (20–60 ms on GPU).')" -ForegroundColor Gray
    Write-Host ""
    Write-Host "  [Piper ONNX]    $(T 'Расход: ~115 МБ диск (piper-tts + голос 63 МБ) | ~150–250 МБ ОЗУ | 0 VRAM' 'Cost: ~115 MB disk (piper-tts + 63 MB voice) | ~150–250 MB RAM | 0 VRAM')" -ForegroundColor Cyan
    Write-Host "                  $(T 'Выхлоп: лёгкая и быстрая офлайн-нейросеть на CPU без нагрузки на видеокарту.' 'Result: lightweight fast offline CPU neural TTS with zero GPU load.')" -ForegroundColor Gray
    Write-Host ""
    Write-Host "  $(T '(Любой движок и голос можно скачать или удалить позже прямо в Настройках.)' '(You can download or delete any engine/voice later directly inside Settings.)')" -ForegroundColor DarkGray
    Write-Host ""

    $wantSilero = Read-YesNo -Prompt (T "Хотите скачать Silero GPU/CPU (~2.5 ГБ на диске, максимальное качество)?" "Download Silero GPU/CPU (~2.5 GB disk, best neural quality)?") -DefaultYes $false
    $wantPiper = Read-YesNo -Prompt (T "Хотите скачать Piper ONNX (~115 МБ на диске, 0 VRAM, быстрый CPU)?" "Download Piper ONNX (~115 MB disk, 0 VRAM, fast CPU neural)?") -DefaultYes $false
}

$needPython = $wantSilero -or $wantPiper

# 1. Check .NET SDK (Dev mode) and Python (only if Silero or Piper selected)
Write-Step (T "Проверка окружения" "Checking environment")

if ($needPython) {
    $pythonInfo = Find-SupportedPython
    if (-not $pythonInfo) {
        Fail-WithGuide `
            -Title (T "Не найден поддерживаемый Python (требуется 3.10, 3.11 или 3.12)." "Supported Python was not found (3.10, 3.11 or 3.12 required).") `
            -Why (T "Python нужен для выбранных нейросетевых движков (Silero / Piper ONNX). Если хотите работать без Python, перезапустите настройку и откажитесь от загрузки моделей — Windows SAPI работает сразу без Python." "Python is required for the selected neural engines (Silero / Piper ONNX). To run without Python, re-run setup and skip downloads — Windows SAPI works immediately without Python.") `
            -Url "https://www.python.org/downloads/release/python-3119/" `
            -Steps @(
                (T "1. Скачайте и запустите 'Windows installer (64-bit)' для Python 3.11 (или 3.10 / 3.12)." "1. Download and run 'Windows installer (64-bit)' for Python 3.11 (or 3.10 / 3.12)."),
                (T "2. На первом экране установщика ОБЯЗАТЕЛЬНО поставьте галочку 'Add python.exe to PATH'." "2. On the first installer screen, check 'Add python.exe to PATH'."),
                (T "3. Завершите установку и заново запустите setup.bat." "3. Finish installation and run setup.bat again.")
            )
    }
    Write-Ok "$(T 'Найден Python' 'Found Python') $($pythonInfo.Version): $($pythonInfo.Executable)"
}
else {
    Write-Ok (T "Нейросетевые движки не выбраны — используется встроенный Windows SAPI (Python не требуется)." "No neural engines selected — using built-in Windows SAPI (Python not required).")
}

if ($checkDotNetSdk) {
    $dotnetCmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    $hasSupportedSdk = $false
    if ($dotnetCmd) {
        $sdks = & dotnet --list-sdks 2>$null
        foreach ($line in $sdks) {
            if ($line -match '^(\d+)\.') {
                $major = [int]$Matches[1]
                if ($major -ge 10) {
                    $hasSupportedSdk = $true
                    Write-Ok "$(T 'Найден .NET SDK' 'Found .NET SDK'): $line"
                }
            }
        }
    }
    if (-not $hasSupportedSdk) {
        Fail-WithGuide `
            -Title (T "Не найден .NET SDK версии 10.0 или выше." ".NET SDK 10.0 or higher was not found.") `
            -Why (T ".NET 10+ SDK нужен для Dev-версии рядом с Anti-Silence.slnx (сборка приложения на C# / WPF)." ".NET 10+ SDK is required in Dev mode next to Anti-Silence.slnx (building the C# / WPF app).") `
            -Url "https://dotnet.microsoft.com/download/dotnet/10.0" `
            -Steps @(
                (T "1. Скачайте и установите .NET 10.0 SDK (x64) по ссылке выше." "1. Download and install .NET 10.0 SDK (x64) from the link above."),
                (T "2. После установки перезапустите окно терминала и снова запустите setup.bat." "2. Reopen your terminal/command prompt and run setup.bat again.")
            )
    }
}
else {
    Write-Ok (T "Автономная сборка: наличие .NET SDK не требуется." "Standalone Release mode: .NET SDK is not required.")
}

# 2. Isolated virtual environment worker/.venv (only when Silero or Piper opted-in)
if ($needPython) {
    Write-Step (T "Подготовка виртуального окружения worker/.venv" "Preparing virtual environment worker/.venv")
    if (-not (Test-Path $venvPython)) {
        & $pythonInfo.Executable -m venv $venvDir
        if ($LASTEXITCODE -ne 0) {
            throw (T "Не удалось создать виртуальное окружение в $venvDir" "Failed to create virtual environment in $venvDir")
        }
        Write-Ok "$(T 'Создано окружение' 'Created environment') $venvDir"
    }
    else {
        Write-Ok "$(T 'Виртуальное окружение уже существует' 'Virtual environment already exists'): $venvDir"
    }
}

$needRussian = (-not $isEn) -or $IncludeRussian
$needEnglish = $isEn -or $IncludeEnglish

# 3A. Optional Silero installation
if ($wantSilero) {
    Write-Step (T "Установка Silero: PyTorch, numpy, scipy, pymorphy3 и модели" "Installing Silero: PyTorch, numpy, scipy, pymorphy3, and models")
    $torchReady = $false
    try {
        $probe = & $venvPython -c "import torch, numpy, scipy, pymorphy3; print(torch.__version__); print(torch.cuda.is_available())" 2>$null
        if ($LASTEXITCODE -eq 0) {
            $torchReady = $true
        }
    }
    catch {
    }

    if (-not $torchReady) {
        $hasNvidia = $false
        try {
            $null = & nvidia-smi -L 2>$null
            if ($LASTEXITCODE -eq 0) { $hasNvidia = $true }
        }
        catch {
        }
        $torchIndex = if ($hasNvidia) { "https://download.pytorch.org/whl/cu128" } else { "https://download.pytorch.org/whl/cpu" }
        Write-Host (T "Установка torch ($torchIndex), numpy, scipy и pymorphy3..." "Installing torch ($torchIndex), numpy, scipy, and pymorphy3...")
        & $venvPython -m pip install --upgrade pip
        & $venvPython -m pip install --upgrade torch --index-url $torchIndex
        if ($LASTEXITCODE -ne 0) {
            throw (T "Ошибка установки PyTorch." "Failed to install PyTorch.")
        }
        & $venvPython -m pip install --upgrade numpy scipy pymorphy3
        if ($LASTEXITCODE -ne 0) {
            throw (T "Ошибка установки numpy, scipy и pymorphy3." "Failed to install numpy, scipy, and pymorphy3.")
        }
    }

    $cudaCheckOutput = & $venvPython -c "import torch; avail=torch.cuda.is_available(); name=torch.cuda.get_device_name(0) if avail else 'CPU only'; print(f'{torch.__version__}|{avail}|{name}')"
    if ($LASTEXITCODE -eq 0) {
        $parts = $cudaCheckOutput.Trim().Split('|')
        Write-Ok "PyTorch $($parts[0]), CUDA available: $($parts[1]), Device: $($parts[2])"
    }

    if (-not (Test-Path $modelsDir)) {
        New-Item -ItemType Directory -Path $modelsDir -Force | Out-Null
    }

    if ($needRussian) {
        $ruModelPath = Join-Path $modelsDir "v5_ru.pt"
        if (-not (Test-Path $ruModelPath) -or ((Get-Item $ruModelPath).Length -lt 10MB)) {
            Write-Host (T "Скачивание Silero v5_ru.pt (~145 МБ)..." "Downloading Silero v5_ru.pt (~145 MB)...")
            Download-FileWithProgress -Url "https://models.silero.ai/models/tts/ru/v5_ru.pt" -Destination $ruModelPath
            Write-Ok "$(T 'Модель сохранена' 'Model saved'): $ruModelPath"
        }
        else {
            Write-Ok "$(T 'Русская модель Silero уже загружена' 'Russian Silero model already present'): $ruModelPath"
        }
    }

    if ($needEnglish) {
        $enModelPath = Join-Path $modelsDir "v3_en.pt"
        if (-not (Test-Path $enModelPath) -or ((Get-Item $enModelPath).Length -lt 10MB)) {
            Write-Host (T "Скачивание Silero v3_en.pt (~55 МБ)..." "Downloading Silero v3_en.pt (~55 MB)...")
            Download-FileWithProgress -Url "https://models.silero.ai/models/tts/en/v3_en.pt" -Destination $enModelPath
            Write-Ok "$(T 'Английская модель сохранена' 'English model saved'): $enModelPath"
        }
        else {
            Write-Ok "$(T 'Английская модель Silero уже загружена' 'English Silero model already present'): $enModelPath"
        }
    }
}

# 3B. Optional Piper ONNX installation (CPU-only, 0 VRAM)
if ($wantPiper) {
    Write-Step (T "Установка Piper ONNX (piper-tts, pymorphy3) и голосовой модели (~63 МБ)" "Installing Piper ONNX (piper-tts, pymorphy3) and voice model (~63 MB)")
    $piperReady = $false
    try {
        $null = & $venvPython -c "import piper_tts, pymorphy3" 2>$null
        if ($LASTEXITCODE -eq 0) { $piperReady = $true }
    }
    catch {
    }

    if (-not $piperReady) {
        & $venvPython -m pip install --upgrade piper-tts pymorphy3
        if ($LASTEXITCODE -ne 0) {
            throw (T "Ошибка установки piper-tts." "Failed to install piper-tts.")
        }
    }
    Write-Ok (T "Пакет piper-tts установлен." "piper-tts package installed.")

    if (-not (Test-Path $piperModelsDir)) {
        New-Item -ItemType Directory -Path $piperModelsDir -Force | Out-Null
    }

    if ($needRussian) {
        $ruOnnx = Join-Path $piperModelsDir "ru_RU-dmitri-medium.onnx"
        $ruCfg = "$ruOnnx.json"
        if (-not (Test-Path $ruOnnx)) {
            Write-Host (T "Скачивание голоса Piper ru_RU-dmitri-medium (~63 МБ)..." "Downloading Piper voice ru_RU-dmitri-medium (~63 MB)...")
            Download-FileWithProgress -Url "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/ru/ru_RU/dmitri/medium/ru_RU-dmitri-medium.onnx" -Destination $ruOnnx
        }
        if (-not (Test-Path $ruCfg)) {
            Download-FileWithProgress -Url "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/ru/ru_RU/dmitri/medium/ru_RU-dmitri-medium.onnx.json" -Destination $ruCfg
        }
        Write-Ok "$(T 'Голос Piper RU готов' 'Piper RU voice ready'): $ruOnnx"
    }

    if ($needEnglish) {
        $enOnnx = Join-Path $piperModelsDir "en_US-lessac-medium.onnx"
        $enCfg = "$enOnnx.json"
        if (-not (Test-Path $enOnnx)) {
            Write-Host (T "Скачивание голоса Piper en_US-lessac-medium (~63 МБ)..." "Downloading Piper voice en_US-lessac-medium (~63 MB)...")
            Download-FileWithProgress -Url "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/lessac/medium/en_US-lessac-medium.onnx" -Destination $enOnnx
        }
        if (-not (Test-Path $enCfg)) {
            Download-FileWithProgress -Url "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/lessac/medium/en_US-lessac-medium.onnx.json" -Destination $enCfg
        }
        Write-Ok "$(T 'Голос Piper EN готов' 'Piper EN voice ready'): $enOnnx"
    }
}

# 4. Check VB-Audio Virtual Cable
Write-Step (T "Проверка драйвера VB-Audio Virtual Cable" "Checking VB-Audio Virtual Cable driver")
$vbFound = $false

try {
    $pnp = Get-PnpDevice -Status OK -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'VB-Audio|CABLE' }
    if ($pnp) { $vbFound = $true }
}
catch {
}

if (-not $vbFound) {
    try {
        $wmiDevices = Get-CimInstance Win32_SoundDevice -ErrorAction SilentlyContinue
        if ($wmiDevices | Where-Object { $_.Name -match 'VB-Audio|CABLE' }) { $vbFound = $true }
    }
    catch {
    }
}

if (-not $vbFound) {
    $mmDevices = Get-ChildItem "HKLM:\SYSTEM\CurrentControlSet\Enum\SWD\MMDEVAPI" -ErrorAction SilentlyContinue |
        ForEach-Object { (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).FriendlyName }
    if ($mmDevices | Where-Object { $_ -match 'VB-Audio|CABLE Input|CABLE Output' }) { $vbFound = $true }
}

if ($vbFound) {
    Write-Ok (T "Устройство VB-Audio Virtual Cable обнаружено в системе." "VB-Audio Virtual Cable device detected.")
}
else {
    Write-Warn (T "VB-Audio Virtual Cable не обнаружен в системе!" "VB-Audio Virtual Cable was not detected!")
    Write-Host "  $(T 'Зачем это нужно:' 'Why this is needed:') $(T 'без виртуального кабеля озвучка будет слышна только вам в наушниках (Self-Monitor), но не пойдёт в голосовой чат игр и Discord.' 'without the virtual cable, TTS speech plays only to your headphones (Self-Monitor) and will not reach games or Discord.')" -ForegroundColor Gray
    Write-Host "  $(T 'Ссылка для скачивания:' 'Download link:') https://vb-audio.com/Cable/" -ForegroundColor Cyan
    Write-Host "  $(T 'Что нужно сделать:' 'What to do:')" -ForegroundColor Yellow
    Write-Host "    $(T '1. Скачайте архив, распакуйте его и запустите VBCABLE_Setup_x64.exe от имени администратора.' '1. Download the archive, extract it, and run VBCABLE_Setup_x64.exe as Administrator.')" -ForegroundColor Yellow
    Write-Host "    $(T '2. Перезагрузите ПК после установки драйвера.' '2. Reboot your PC after installing the driver.')" -ForegroundColor Yellow
    Write-Host "    $(T '3. В Параметрах звука Windows выберите CABLE Output микрофоном по умолчанию.' '3. Set CABLE Output as your default recording microphone in Windows Sound settings.')" -ForegroundColor Yellow
}

# 5. Build .NET Solution (source repository only)
if ($needsBuild) {
    Write-Step (T "Сборка решения .NET (Release)" "Building .NET solution (Release)")
    & dotnet build $solutionPath -c Release
    if ($LASTEXITCODE -ne 0) {
        throw (T "Сборка dotnet build завершилась с ошибкой." "dotnet build failed.")
    }
    Write-Ok (T "Сборка Release успешно завершена." "Release build completed successfully.")
}

# 6. Persist initial language, chosen TTS provider, default speaker, firstRunCompleted, and localized presets
$selectedProvider = if ($wantSilero) {
    "SileroSidecar"
}
elseif ($wantPiper) {
    "PiperOnnx"
}
else {
    "WindowsSapi"
}

$selectedSpeaker = switch ($selectedProvider) {
    "SileroSidecar" { if ($isEn) { "en_0" } else { "aidar" } }
    "PiperOnnx"     { if ($isEn) { "en_US-lessac-medium" } else { "ru_RU-dmitri-medium" } }
    default         { "default" }
}

$outputDir = if (-not [string]::IsNullOrWhiteSpace($TargetOutputDir) -and (Test-Path $TargetOutputDir)) {
    $TargetOutputDir
}
elseif ($prebuiltExe) {
    Split-Path -Parent $prebuiltExe
}
else {
    Join-Path $repoRoot "src\GameTtsOverlay.App\bin\Release\net10.0-windows"
}
$exePath = Join-Path $outputDir "GameTtsOverlay.exe"
$configsDir = Join-Path $outputDir "configs"
$outSettingsPath = Join-Path $configsDir "appsettings.json"
$srcSettingsPath = Join-Path $repoRoot "src\GameTtsOverlay.App\configs\appsettings.json"
$outPresetsPath = Join-Path $configsDir "presets.json"

if (Test-Path $outputDir) {
    if (-not (Test-Path $configsDir)) {
        New-Item -ItemType Directory -Path $configsDir -Force | Out-Null
    }
    Write-Step (T "Применение конфигурации ($($Language.ToUpperInvariant()), движок: $selectedProvider)" "Applying configuration ($($Language.ToUpperInvariant()), provider: $selectedProvider)")

    $settingsSource = if (Test-Path $outSettingsPath) { $outSettingsPath } elseif (Test-Path $srcSettingsPath) { $srcSettingsPath } else { $null }
    if ($settingsSource) {
        $settingsObj = Get-Content -Path $settingsSource -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    else {
        $settingsObj = [pscustomobject]@{}
    }
    $settingsObj | Add-Member -NotePropertyName "firstRunCompleted" -NotePropertyValue $true -Force
    $settingsObj | Add-Member -NotePropertyName "uiLanguage" -NotePropertyValue $Language -Force
    $settingsObj | Add-Member -NotePropertyName "language" -NotePropertyValue $Language -Force
    $settingsObj | Add-Member -NotePropertyName "provider" -NotePropertyValue $selectedProvider -Force
    $settingsObj | Add-Member -NotePropertyName "speaker" -NotePropertyValue $selectedSpeaker -Force

    Save-Utf8Json -Data $settingsObj -Path $outSettingsPath
    Write-Ok "$(T 'Сохранены настройки' 'Saved settings'): $outSettingsPath (provider=$selectedProvider, lang=$Language, speaker=$selectedSpeaker)"

    if ($ResetPresets -or (Test-IsUntouchedDefaultPresets -PresetsFilePath $outPresetsPath)) {
        $presetsData = Get-DefaultPresetsData -English $isEn
        Save-Utf8Json -Data $presetsData -Path $outPresetsPath
        Write-Ok "$(T 'Созданы начальные быстрые фразы' 'Initialized default quick presets') ($($Language.ToUpperInvariant())): $outPresetsPath"
    }
    else {
        Write-Ok (T "Пользовательские пресеты сохранены без изменений." "Existing custom presets preserved.")
    }
}

# 7. Create shortcut next to scripts
$shortcutPath = Join-Path $repoRoot "Anti-Silence.lnk"
if (Test-Path $exePath) {
    Write-Step (T "Создание ярлыка Anti-Silence.lnk" "Creating shortcut Anti-Silence.lnk")
    $wshShell = New-Object -ComObject WScript.Shell
    $shortcut = $wshShell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $exePath
    $shortcut.WorkingDirectory = $outputDir
    $shortcut.IconLocation = "$exePath,0"
    $shortcut.Description = "Anti-Silence — Offline Gaming TTS Overlay"
    $shortcut.Save()
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut)
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($wshShell)
    Write-Ok "$(T 'Ярлык создан/обновлён' 'Shortcut created/updated'): $shortcutPath"
}

Write-Host "`n$(T 'Настройка завершена! Запускайте приложение через ярлык Anti-Silence.lnk или напрямую:' 'Setup complete! Launch the app via Anti-Silence.lnk or directly:') $exePath" -ForegroundColor Green
if ($FromAppFirstRun -and $isInteractive) {
    Write-Host ""
    [void](Read-Host (T "Нажмите Enter, чтобы перейти к приложению" "Press Enter to continue to the application"))
}
