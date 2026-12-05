@echo off
chcp 65001 >nul
setlocal
if not "%~1"=="" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" %*
    goto :after_ps
)
echo.
echo Choose language / Выберите язык:
echo   [1] Русский (RU)
echo   [2] English (ENG)
echo.
choice /c 12 /n /m "Enter 1 or 2 [1=RU, 2=ENG]: "
if errorlevel 2 (
    set "LANG_ARG=-Language en"
) else (
    set "LANG_ARG=-Language ru"
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" %LANG_ARG%
:after_ps
set EXIT_CODE=%ERRORLEVEL%
if not "%EXIT_CODE%"=="0" (
    echo.
    echo [ERROR] Setup failed with exit code %EXIT_CODE%.
    pause
    exit /b %EXIT_CODE%
)
echo.
echo Done! Press any key to exit...
pause >nul
