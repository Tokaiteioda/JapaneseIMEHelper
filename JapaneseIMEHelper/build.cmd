@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "FRAMEWORK=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "WPF=%FRAMEWORK%\WPF"
if not exist "%FRAMEWORK%\csc.exe" (
    echo The 64-bit .NET Framework compiler is missing. 1>&2
    exit /b 1
)
"%FRAMEWORK%\csc.exe" /nologo /warnaserror+ /platform:x64 /target:winexe /optimize+ ^
    "/r:%WPF%\UIAutomationClient.dll" "/r:%WPF%\UIAutomationTypes.dll" "/r:%WPF%\WindowsBase.dll" ^
    "/out:%~dp0JapaneseIMEHelper.Native.exe" "%~dp0native\*.cs"
if errorlevel 1 exit /b 1
echo Built JapaneseIMEHelper.Native.exe
exit /b 0
