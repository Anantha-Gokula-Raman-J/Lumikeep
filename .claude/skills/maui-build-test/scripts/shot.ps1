param([Parameter(Mandatory)][string]$Name)
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')
$dir = Join-Path $root '_workspace\screens'
New-Item -ItemType Directory -Force $dir | Out-Null
$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
$out = Join-Path $dir "$Name.png"
& $adb shell screencap -p /sdcard/__shot.png
& $adb pull /sdcard/__shot.png $out | Out-Null
Write-Host $out
