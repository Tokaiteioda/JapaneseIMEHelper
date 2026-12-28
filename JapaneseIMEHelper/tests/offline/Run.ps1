param([string]$Project = (Join-Path $PSScriptRoot '..\..'))
$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path -LiteralPath (Join-Path $Project 'native')).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path (Split-Path -Parent $compiler) 'WPF'
$temporary = Join-Path ([System.IO.Path]::GetTempPath()) ('JIH-offline-' + [guid]::NewGuid().ToString('N'))
$binary = Join-Path $temporary 'OfflineDecisions.exe'
$testSource = Join-Path $PSScriptRoot 'OfflineTests.cs'
$fakes = 'GetAsyncKeyState','CallNextHookEx','SendInput','GetKeyboardLayout','GetGUIThreadInfo',
    'GetWindowThreadProcessId','GetForegroundWindow','GetAncestor','SendMessageTimeout','ImmGetDefaultIMEWnd','PostThreadMessage'

# Keep application decisions intact. Provide in-memory API doubles and make
# any unexpected Win32 call fail immediately. Production Main is never run.
function ConvertTo-OfflineSource([string]$source) {
    $pattern = '(?m)^\s*\[DllImport\([^\r\n]*?\)\]\s*private static extern (\w+) (\w+)\(([^;]*)\);'
    [regex]::Replace($source,$pattern,{
        param($match)
        $name = $match.Groups[2].Value
        if ($name -in $fakes) { return '' }
        return '    private static ' + $match.Groups[1].Value + ' ' + $name + '(' + $match.Groups[3].Value +
            ') { throw new NotSupportedException("Unexpected native call: ' + $name + '"); }'
    })
}

$sources = @{}
foreach ($name in 'KeyboardWorker','KeyboardHook','Selection','Context','ImeMode','Detector','Editor') {
    $path = Join-Path $Project "$name.cs"
    $sources[$name] = Get-Content -Raw -LiteralPath $path -Encoding UTF8
    Write-Output "$name.cs $((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)"
}
$snapshot = [regex]::Match($sources.Detector, '(?ms)^internal sealed class Snapshot\s*\{.*?^\}').Value
$flags = [regex]::Match($sources.Detector,'private const int GuiUnavailableFlags\s*=\s*[^;]+;').Value
$identity = [regex]::Match($sources.Editor, '(?ms)^    internal static bool SameIdentity\(.*?^    \}').Value
if (!$snapshot -or !$identity -or !$flags) { throw 'Snapshot or identity declaration changed. Review test fixtures.' }
$units = @{ 'Models' = "using System;`n$snapshot`ninternal static partial class Detector {`n$flags`n$identity`n}" }
foreach ($name in 'KeyboardWorker','KeyboardHook','Selection','Context','ImeMode') {
    $units[$name] = ConvertTo-OfflineSource $sources[$name]
}
$units['Tests'] = Get-Content -Raw -LiteralPath $testSource -Encoding UTF8
foreach ($unit in $units.Values) {
    if ($unit -match 'DllImport|LibraryImport|static\s+extern|GetDelegateForFunctionPointer|TEST_TYPED_INPUT') {
        throw 'Unexpected native or integration-only code in offline test.'
    }
}

$generated = @()
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    foreach ($name in $units.Keys) {
        $path = Join-Path $temporary "$name.cs"
        Set-Content -LiteralPath $path -Value $units[$name] -Encoding UTF8
        $generated += $path
    }
    & $compiler /nologo /platform:x64 /target:exe /main:OfflineTests /optimize+ /warnaserror+ "/out:$binary" `
        "/r:$wpf\WindowsBase.dll" "/r:$wpf\UIAutomationClient.dll" "/r:$wpf\UIAutomationTypes.dll" @generated
    if ($LASTEXITCODE) { throw 'Offline test compilation failed' }
    & $binary
    $result = $LASTEXITCODE
} finally {
    foreach ($path in ($generated + $binary)) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
    }
    if (!(Get-ChildItem -LiteralPath $temporary -Force)) { Remove-Item -LiteralPath $temporary }
}
exit $result
