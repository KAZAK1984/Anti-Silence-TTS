@echo off
chcp 65001 >nul
setlocal
set "ROOT=%~dp0"
set "FORCE=0"
set "LANG_CHOICE=1"
if /i "%~1"=="-y" set "FORCE=1"
if /i "%~1"=="/y" set "FORCE=1"
if /i "%~2"=="en" set "LANG_CHOICE=2"
echo =====================================================
echo  Anti-Silence: Reset Settings to Factory Defaults
echo  Сброс настроек и пресетов к заводским
echo =====================================================
echo.
if "%FORCE%"=="1" goto :do_reset
choice /c YN /n /m "Reset appsettings.json and presets.json to defaults? [Y/N]: "
if errorlevel 2 goto :cancelled
echo.
echo Default language / Язык по умолчанию:
echo   [1] Русский (RU)
echo   [2] English (ENG)
choice /c 12 /n /m "Choose 1 or 2 [1=RU, 2=ENG]: "
if errorlevel 2 (set "LANG_CHOICE=2") else (set "LANG_CHOICE=1")
:do_reset
taskkill /f /im GameTtsOverlay.exe >nul 2>&1
powershell -NoProfile -ExecutionPolicy Bypass -Command "$root = '%ROOT%'; $isEn = ('%LANG_CHOICE%' -eq '2'); $srcApp = Join-Path $root 'src\GameTtsOverlay.App\appsettings.json'; $srcPre = Join-Path $root 'src\GameTtsOverlay.App\presets.json'; $targets = @((Join-Path $root 'src\GameTtsOverlay.App\bin\Release\net10.0-windows'), (Join-Path $root 'src\GameTtsOverlay.App\bin\Debug\net10.0-windows')); foreach ($dir in $targets) { if (-not (Test-Path $dir)) { continue }; $dstApp = Join-Path $dir 'appsettings.json'; $dstPre = Join-Path $dir 'presets.json'; $cfg = Get-Content $srcApp -Raw -Encoding UTF8 | ConvertFrom-Json; if ($isEn) { $cfg.uiLanguage = 'en'; $cfg.language = 'en'; $cfg.speaker = 'en_0' } else { $cfg.uiLanguage = 'ru'; $cfg.language = 'ru'; $cfg.speaker = 'aidar' }; $raw = $cfg | ConvertTo-Json -Depth 5; $json = [regex]::Replace($raw, '\\u([0-9a-fA-F]{4})', { param($m) [char][Convert]::ToInt32($m.Groups[1].Value, 16) }); [System.IO.File]::WriteAllText($dstApp, $json, (New-Object System.Text.UTF8Encoding($false))); if ($isEn) { if (Test-Path $dstPre) { Remove-Item $dstPre -Force } } else { Copy-Item $srcPre $dstPre -Force }; Write-Host \"[OK] Reset: $dir\" }"
if errorlevel 1 goto :failed
echo.
echo Done! Factory defaults restored.
if "%FORCE%"=="0" pause >nul
exit /b 0
:cancelled
echo Cancelled.
exit /b 0
:failed
echo [ERROR] Reset failed.
if "%FORCE%"=="0" pause
exit /b 1
