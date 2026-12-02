param([string]$Avd = 'Medium_Phone', [switch]$Wipe, [int]$TimeoutSec = 300)
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$adb = Join-Path $sdk 'platform-tools\adb.exe'
$emu = Join-Path $sdk 'emulator\emulator.exe'
$running = (& $adb devices) -match 'emulator-\d+\s+device'
if ($running -and -not $Wipe) { Write-Host 'emulator already running'; exit 0 }
if ($running) { & $adb emu kill | Out-Null; Start-Sleep -Seconds 5 }
$emuArgs = @('-avd', $Avd, '-no-snapshot-load', '-no-boot-anim', '-gpu', 'auto')
if ($Wipe) { $emuArgs += '-wipe-data' }
Start-Process -FilePath $emu -ArgumentList $emuArgs -WindowStyle Minimized
& $adb wait-for-device
$deadline = (Get-Date).AddSeconds($TimeoutSec)
while ((Get-Date) -lt $deadline) {
    if ((& $adb shell getprop sys.boot_completed 2>$null).Trim() -eq '1') { Write-Host 'booted'; exit 0 }
    Start-Sleep -Seconds 3
}
Write-Error 'emulator did not finish booting'; exit 1
