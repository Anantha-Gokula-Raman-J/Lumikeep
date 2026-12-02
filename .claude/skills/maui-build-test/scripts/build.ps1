param(
    [ValidateSet('core', 'android', 'windows', 'all')][string]$Target = 'core',
    [switch]$Deploy,
    [string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')
$app = Join-Path $root 'src\Lumikeep.App\Lumikeep.App.csproj'
$tests = Join-Path $root 'tests\Lumikeep.Core.Tests\Lumikeep.Core.Tests.csproj'
$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'

function Invoke-Step($name, [scriptblock]$block) {
    Write-Host "== $name" -ForegroundColor Cyan
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$name failed (exit $LASTEXITCODE)" }
}

if ($Target -in 'core', 'all') {
    Invoke-Step 'unit tests' { dotnet test $tests -c $Configuration --nologo -v q }
}
if ($Target -in 'android', 'all') {
    Invoke-Step 'android build' { dotnet build $app -f net10.0-android -c $Configuration --nologo -v q }
    if ($Deploy) {
        $apk = Get-ChildItem (Join-Path $root "src\Lumikeep.App\bin\$Configuration\net10.0-android") -Filter '*-Signed.apk' | Select-Object -First 1
        if (-not $apk) { throw 'signed apk not found' }
        Invoke-Step 'install' { & $adb install -r $apk.FullName }
        Invoke-Step 'launch' { & $adb shell monkey -p com.lumikeep.app -c android.intent.category.LAUNCHER 1 }
    }
}
if ($Target -in 'windows', 'all') {
    Invoke-Step 'windows build' { dotnet build $app -f net10.0-windows10.0.19041.0 -c $Configuration --nologo -v q }
}
Write-Host 'done' -ForegroundColor Green
