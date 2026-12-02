param([Parameter(Mandatory)][string]$Text, [int]$Index = 0, [switch]$List, [int]$Retries = 6)
# Finds a node by text or content-desc in a uiautomator dump and taps its centre. Retries while the UI settles.
$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
$tmp = Join-Path $env:TEMP 'lumikeep_ui.xml'
for ($attempt = 0; $attempt -le $Retries; $attempt++) {
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
    & $adb shell rm -f /sdcard/ui.xml 2>$null | Out-Null
    & $adb shell uiautomator dump /sdcard/ui.xml 2>$null | Out-Null
    & $adb pull /sdcard/ui.xml $tmp 2>$null | Out-Null
    if (-not (Test-Path $tmp)) { Start-Sleep -Milliseconds 1500; continue }
    [xml]$xml = Get-Content $tmp -Raw -Encoding UTF8
    if ($List) {
        $xml.SelectNodes('//node') | Where-Object { $_.text -or $_.'content-desc' } | ForEach-Object { "{0} | {1} | {2}" -f $_.text, $_.'content-desc', $_.bounds }
        exit 0
    }
    $nodes = @($xml.SelectNodes('//node') | Where-Object { $_.text -eq $Text -or $_.'content-desc' -eq $Text })
    if ($nodes.Count -gt $Index) {
        $node = $nodes[$Index]
        if ($node.bounds -match '\[(\d+),(\d+)\]\[(\d+),(\d+)\]') {
            $x = ([int]$Matches[1] + [int]$Matches[3]) / 2; $y = ([int]$Matches[2] + [int]$Matches[4]) / 2
            & $adb shell input tap ([int]$x) ([int]$y)
            Write-Host "tapped '$Text' at $x,$y"
            exit 0
        }
    }
    Start-Sleep -Milliseconds 1500
}
Write-Error "no node with text/content-desc '$Text'"
exit 1
