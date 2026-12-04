[CmdletBinding()]
param([switch]$Test)

$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot 'bin'
$portable = Join-Path $output 'portable'
$chromeFolder = Join-Path $portable 'chrome'
$bridgeFolder = Join-Path $portable 'bin'

& (Join-Path $PSScriptRoot 'build.ps1') -Test:$Test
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
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "/win32icon:$icon" "/out:$setup" $setupSource
if ($LASTEXITCODE -ne 0) { throw 'The portable Chrome setup failed to compile.' }

$zip = Join-Path $output 'Screen Session Timer - Windows x64.zip'
Compress-Archive -LiteralPath @(
    (Join-Path $portable 'Screen Session Timer.exe'), (Join-Path $portable 'Update Screen Session Timer.exe'),
    $setup, (Join-Path $portable 'Start here.txt'),
    (Join-Path $portable 'LICENSE'), $chromeFolder, $bridgeFolder
) -DestinationPath $zip -Force
Write-Output $zip
