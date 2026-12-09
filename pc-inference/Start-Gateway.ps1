param([switch]$AdbReverse, [switch]$DebugMode)

$ErrorActionPreference = 'Stop'
$gatewayPython = Join-Path $PSScriptRoot '.venv/Scripts/python.exe'
if (-not (Test-Path -LiteralPath $gatewayPython)) {
    throw 'Run uv sync using the local_only Python before starting the gateway.'
}

if ($AdbReverse) {
    $adbCommand = Get-Command adb.exe -ErrorAction SilentlyContinue
    $adbPath = 'C:/Program Files/Unity/Hub/Editor/6000.3.30f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb.exe'
    if ($adbCommand) {
        $adbPath = $adbCommand.Source
    }
    & $adbPath reverse tcp:8765 tcp:8765
    if ($LASTEXITCODE -ne 0) {
        throw 'adb reverse failed. Check the USB connection and accept the debugging prompt on PICO.'
    }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $gatewayArgs = @('-m', 'inspire_gateway')
    if ($DebugMode) {
        $gatewayArgs += '--debug'
    }
    & $gatewayPython @gatewayArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Gateway exited with code $LASTEXITCODE."
    }
} finally {
    Pop-Location
}
