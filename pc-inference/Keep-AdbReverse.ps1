param(
    [string]$AdbPath,
    [int]$IntervalSeconds = 3,
    [int]$ParentProcessId = 0
)

# adb writes daemon messages to stderr; keep watching through them.
$ErrorActionPreference = 'Continue'

if (-not $AdbPath) {
    $adbCommand = Get-Command adb.exe -ErrorAction SilentlyContinue
    $AdbPath = 'C:/Program Files/Unity/Hub/Editor/6000.3.30f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb.exe'
    if ($adbCommand) {
        $AdbPath = $adbCommand.Source
    }
}
if (-not (Test-Path -LiteralPath $AdbPath)) {
    throw "adb.exe was not found: $AdbPath"
}

Write-Host 'Watching adb reverse tcp:8765.'
while ($ParentProcessId -eq 0 -or (Get-Process -Id $ParentProcessId -ErrorAction SilentlyContinue)) {
    foreach ($line in & $AdbPath devices) {
        if ($line -notmatch '^(\S+)\tdevice$') {
            continue
        }
        $serial = $Matches[1]
        $mappings = & $AdbPath -s $serial reverse --list
        if ($mappings -match 'tcp:8765 tcp:8765') {
            continue
        }
        & $AdbPath -s $serial reverse tcp:8765 tcp:8765 | Out-Null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "$(Get-Date -Format HH:mm:ss) Restored adb reverse on $serial."
        }
    }
    Start-Sleep -Seconds $IntervalSeconds
}
