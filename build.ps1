[CmdletBinding()]
param([switch]$Test, [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The 64-bit .NET Framework C# compiler is required. Build on 64-bit Windows.'
}
$speech = Resolve-Path (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll') -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty Path
if (-not $speech) {
    throw 'The .NET Framework System.Speech assembly is required to build the Windows app. Use the Windows download if you only need to run it.'
}

$output = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$application = Join-Path $output 'Screen Session Timer.exe'
$updater = Join-Path $output 'Update Screen Session Timer.exe'
$iconTool = Join-Path $output 'make-tray-icon.exe'
$icon = Join-Path $output 'ScreenSessionTimer.ico'
$timerSource = Join-Path $PSScriptRoot 'src\ScreenSessionTimer.cs'
if ($Version) {
    # Stamp the release version (derived by the release workflow) into a
    # copy of the main source; the checked-in attribute stays the local
    # default. The updater compares this assembly version with the
    # release tag, so a release build must carry the release version.
    $stamped = [IO.File]::ReadAllText($timerSource) -replace `
        'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(`"$Version.0`")"
    if ($stamped -notmatch [regex]::Escape("AssemblyVersion(`"$Version.0`")")) {
        throw 'The assembly version was not stamped.'
    }
    $timerSource = Join-Path $output 'ScreenSessionTimer.stamped.cs'
    [IO.File]::WriteAllText($timerSource, $stamped)
    $versionInfo = Join-Path $output 'AssemblyVersionInfo.cs'
    [IO.File]::WriteAllText($versionInfo,
        "[assembly: System.Reflection.AssemblyVersion(`"$Version.0`")]`r`n" +
        "[assembly: System.Reflection.AssemblyFileVersion(`"$Version.0`")]`r`n")
}
$settingsSource = Join-Path $PSScriptRoot 'src\TimerSettings.cs'
$dailyUsageSource = Join-Path $PSScriptRoot 'src\DailyUsage.cs'
$overlaySource = Join-Path $PSScriptRoot 'src\OverlayControls.cs'
$iconSource = Join-Path $PSScriptRoot 'tools\TrayIconBuilder.cs'
$testSource = Join-Path $PSScriptRoot 'tests\OverlayUiTest.cs'
$chromeSource = Join-Path $PSScriptRoot 'src\ChromePlayback.cs'
$usageLogSource = Join-Path $PSScriptRoot 'src\UsageLog.cs'
$languageTimeSource = Join-Path $PSScriptRoot 'src\LanguageTime.cs'
$sessionLogSource = Join-Path $PSScriptRoot 'src\SessionLog.cs'
$familySource = Join-Path $PSScriptRoot 'src\FamilyNetwork.cs'
$familyControls = Join-Path $PSScriptRoot 'src\FamilyControls.cs'
$bridgeSource = Join-Path $PSScriptRoot 'tools\ChromeTimerBridge.cs'
$bridge = Join-Path $output 'ChromeTimerBridge.exe'
$bridgeStamp = Join-Path $output 'chrome-bridge-build.txt'
$bridgeFlags = @('/target:exe', '/optimize+', '/r:System.Web.Extensions.dll')
$bridgeFingerprint = ($bridgeFlags + @(Get-FileHash -LiteralPath $bridgeSource,$chromeSource | Select-Object -ExpandProperty Hash)) -join ' '
$rebuildBridge = -not (Test-Path -LiteralPath $bridge) -or
    -not (Test-Path -LiteralPath $bridgeStamp) -or
    [IO.File]::ReadAllText($bridgeStamp) -cne $bridgeFingerprint

function Assert-BuildTargetAvailable([string]$Path, [string]$Advice) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    try {
        $file = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        $file.Dispose()
    }
    catch [IO.IOException] { throw $Advice }
}

Assert-BuildTargetAvailable $application 'Exit Screen Session Timer from the tray and run the command again.'
Assert-BuildTargetAvailable $updater 'Close any other Screen Session Timer updater and run the command again.'
if ($rebuildBridge) {
    Assert-BuildTargetAvailable $bridge 'The Chrome bridge needs an update. Exit Chrome, then run the command again.'
}

function Invoke-Compiler([string[]]$CompilerArguments) {
    & $compiler /nologo /platform:x64 /codepage:65001 @CompilerArguments
    if ($LASTEXITCODE -ne 0) { throw "C# compilation failed with exit code $LASTEXITCODE." }
}

Invoke-Compiler @('/target:exe', '/r:System.Drawing.dll', "/out:$iconTool", $iconSource)
& $iconTool $icon
if ($LASTEXITCODE -ne 0) { throw 'Tray icon generation failed.' }

Invoke-Compiler @(
    '/target:winexe', '/optimize+', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Security.dll', "/r:$speech",
    "/win32icon:$icon", "/resource:$icon,ScreenSessionTimer.Tray.ico", "/out:$application", $timerSource, $settingsSource, $dailyUsageSource, $overlaySource, $chromeSource, $familySource, $familyControls, $usageLogSource, $sessionLogSource, $languageTimeSource
)
$updaterVersion = if ($Version) { @(Join-Path $output 'AssemblyVersionInfo.cs') } else { @() }
Invoke-Compiler (@('/target:exe','/optimize+', "/win32icon:$icon", "/out:$updater") + $updaterVersion + @(
    ('/resource:' + (Join-Path $PSScriptRoot 'tools\RunUpdate.ps1') + ',ScreenSessionTimer.RunUpdate.ps1'),
    (Join-Path $PSScriptRoot 'tools\UpdateLauncher.cs')))
if ($rebuildBridge) {
    Invoke-Compiler ($bridgeFlags + @("/out:$bridge", $bridgeSource, $chromeSource))
    [IO.File]::WriteAllText($bridgeStamp, $bridgeFingerprint)
}

foreach ($executable in @($application, $updater, $bridge)) {
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "The build did not produce $executable."
    }
}

$chrome = Join-Path $PSScriptRoot 'chrome'
$extensionFiles = Get-ChildItem -LiteralPath $chrome -Recurse -File | Sort-Object FullName
$extensionFingerprint = ($extensionFiles | ForEach-Object {
    $_.FullName.Substring($chrome.Length + 1) + ' ' + (Get-FileHash -LiteralPath $_.FullName).Hash
}) -join [Environment]::NewLine
[IO.File]::WriteAllText((Join-Path $output 'chrome-extension-build.txt'), $extensionFingerprint)

if ($Test) {
    $checks = Join-Path $output 'self-test.log'
    if (Test-Path -LiteralPath $checks) { Clear-Content -LiteralPath $checks }
    $process = Start-Process -FilePath $application -ArgumentList @('--self-test', '--log', ('"' + $checks + '"')) -WindowStyle Hidden -Wait -PassThru
    Get-Content -LiteralPath $checks
    if ($process.ExitCode -ne 0) { throw 'The application self-test failed.' }

    $uiTest = Join-Path $output 'overlay-ui-test.exe'
    Invoke-Compiler @('/target:exe', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', "/out:$uiTest", $overlaySource, $settingsSource, $dailyUsageSource, $chromeSource, $testSource)
    & $uiTest (Join-Path $output 'overlay.png') (Join-Path $output 'overlay-warning.png') $output
    if ($LASTEXITCODE -ne 0) { throw 'The overlay UI test failed.' }

    $bridgeTest = Join-Path $output 'chrome-bridge-test.exe'
    $bridgeTestSource = Join-Path $PSScriptRoot 'tests\ChromeBridgeTest.cs'
    Invoke-Compiler @('/target:exe', '/main:ChromeBridgeTest', '/r:System.Web.Extensions.dll',
        "/out:$bridgeTest", $bridgeSource, $chromeSource, $bridgeTestSource)
    & $bridgeTest $output
    if ($LASTEXITCODE -ne 0) { throw 'The Chrome native bridge test failed.' }
    # In Windows PowerShell, which is what the updater runs in.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'tests\updater.test.ps1') -Bridge $bridge
    if ($LASTEXITCODE -ne 0) { throw 'The updater test failed.' }
    & node (Join-Path $PSScriptRoot 'tests\chrome-playback.test.cjs')
    if ($LASTEXITCODE -ne 0) { throw 'The Chrome extension tests failed.' }
}

Write-Output $application
