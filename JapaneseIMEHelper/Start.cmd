@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "AHK="
for %%A in (
    "runtime\AutoHotkey64.exe"
    "%ProgramW6432%\AutoHotkey\v2\AutoHotkey64.exe"
    "%ProgramFiles%\AutoHotkey\v2\AutoHotkey64.exe"
    "%LocalAppData%\Programs\AutoHotkey\v2\AutoHotkey64.exe"
    "%LocalAppData%\AutoHotkey\v2\AutoHotkey64.exe"
) do if not defined AHK if exist "%%~A" set "AHK=%%~fA"
if not defined AHK (
    echo AutoHotkey v2 x64 is required. See README.md.
    echo You can also place AutoHotkey64.exe in the runtime folder.
    goto fail
)
if /i "%~1"=="--stop" goto stop
if not exist "JapaneseIMEHelper.Native.exe" (
    if not exist "build.cmd" (
        echo JapaneseIMEHelper.Native.exe is missing. Extract the complete package.
        goto fail
    )
    call .\build.cmd
    if errorlevel 1 goto fail
)
start "" "%AHK%" "%CD%\JapaneseIMEHelper.ahk"
if errorlevel 1 goto fail
goto done
:stop
start "" /wait "%AHK%" "%CD%\StopHelper.ahk"
if errorlevel 1 goto fail
:done
popd
exit /b 0
:fail
popd
pause
exit /b 1
