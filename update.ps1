[CmdletBinding()]
param([switch]$NoStart)

$ErrorActionPreference = 'Stop'

function Invoke-RepoGit([string[]]$GitArguments) {
    & git -C $PSScriptRoot @GitArguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed with exit code $LASTEXITCODE." }
}

if (-not $NoStart) {
    $timer = $null
    if ([Threading.Mutex]::TryOpenExisting('Local\RobloxTimerMvp', [ref]$timer)) {
        $timer.Dispose()
        throw 'Exit Screen Session Timer from its tray menu before updating.'
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot '.git'))) {
    throw 'Run update.ps1 from a Git clone of Screen Session Timer.'
}
if (@(Invoke-RepoGit @('status', '--porcelain')).Count -ne 0) {
    throw 'This checkout has local changes. Commit or stash them before running the updater.'
}

$output = Join-Path $PSScriptRoot 'bin'
$extensionStamp = Join-Path $output 'chrome-extension-build.txt'
$previousExtension = if (Test-Path -LiteralPath $extensionStamp) { [IO.File]::ReadAllText($extensionStamp) }

Invoke-RepoGit @('pull', '--ff-only')
& (Join-Path $PSScriptRoot 'build.ps1')

if ($previousExtension -cne [IO.File]::ReadAllText($extensionStamp)) {
    Write-Host 'If you use Chrome playback, reload Screen Session Timer at chrome://extensions and refresh open video tabs.'
}

if (-not $NoStart) {
    Start-Process -FilePath (Join-Path $output 'Screen Session Timer.exe') -WindowStyle Normal
}
