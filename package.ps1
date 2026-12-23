[CmdletBinding()]
param([switch]$Test, [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)

$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot 'bin'
$portable = Join-Path $output 'portable'
$chromeFolder = Join-Path $portable 'chrome'
$bridgeFolder = Join-Path $portable 'bin'

if ($Version) { & (Join-Path $PSScriptRoot 'build.ps1') -Test:$Test -Version $Version }
else { & (Join-Path $PSScriptRoot 'build.ps1') -Test:$Test }
New-Item -ItemType Directory -Path $chromeFolder,$bridgeFolder -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $output 'Screen Session Timer.exe') -Destination $portable -Force
Copy-Item -LiteralPath (Join-Path $output 'Update Screen Session Timer.exe') -Destination $portable -Force
Copy-Item -LiteralPath (Join-Path $output 'ChromeTimerBridge.exe') -Destination $bridgeFolder -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'tools\Start here.txt') -Destination $portable -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $portable -Force
foreach ($name in @('manifest.json','playback.js','content.js','worker.js')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "chrome\$name") -Destination $chromeFolder -Force
}

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$icon = Join-Path $output 'ScreenSessionTimer.ico'
$setup = Join-Path $portable 'Set Up Chrome.exe'
$setupSource = Join-Path $PSScriptRoot 'tools\ChromeSetup.cs'
$setupVersion = if ($Version) { @(Join-Path $output 'AssemblyVersionInfo.cs') } else { @() }
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "/win32icon:$icon" "/out:$setup" $setupSource @setupVersion
if ($LASTEXITCODE -ne 0) { throw 'The portable Chrome setup failed to compile.' }

# Must match the release asset name the updater and README download.
$zip = Join-Path $output 'Screen-Session-Timer-Windows-x64.zip'
$files = @(
    'Screen Session Timer.exe', 'Update Screen Session Timer.exe', 'Set Up Chrome.exe', 'Start here.txt', 'LICENSE',
    'chrome/manifest.json', 'chrome/playback.js', 'chrome/content.js', 'chrome/worker.js', 'bin/ChromeTimerBridge.exe'
)
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$pending = Join-Path $output ('.windows-package-' + [Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $archive = [IO.Compression.ZipFile]::Open($pending, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, (Join-Path $portable $file), $file, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $archive.Dispose() }
    if ([IO.File]::Exists($zip)) { [IO.File]::Replace($pending, $zip, [NullString]::Value) }
    else { [IO.File]::Move($pending, $zip) }
} finally { [IO.File]::Delete($pending) }
Write-Output $zip
