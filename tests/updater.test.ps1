# Runs the real updater functions from tools/RunUpdate.ps1 on a made-up
# installation and release. Only the network, the timer process and starting
# programs are replaced, so nothing outside a temporary folder is touched.
param([Parameter(Mandatory = $true)][string]$Bridge)

$ErrorActionPreference = 'Stop'
$script = Join-Path (Split-Path $PSScriptRoot -Parent) 'tools/RunUpdate.ps1'
$parsed = [Management.Automation.Language.Parser]::ParseFile($script, [ref]$null, [ref]$null)
foreach ($statement in $parsed.EndBlock.Statements) {
    if ($statement -is [Management.Automation.Language.FunctionDefinitionAst] -or
        ($statement.Extent.Text -match '^\$(appName|updaterName|assetName|bridgeName|repository|closeChrome)\s*=')) {
        . ([scriptblock]::Create($statement.Extent.Text))
    }
}

$root = Join-Path ([IO.Path]::GetTempPath()) ('sst-updater-test-' + [Guid]::NewGuid().ToString('N'))
$calls = New-Object Collections.Generic.List[string]
$statuses = New-Object Collections.Generic.List[string]
function Write-UpdateStatus([string]$Message) { $statuses.Add($Message) }
function Get-RunningTimer([string]$Application, [switch]$ThisCopyOnly) { return 'timer' }
function Stop-TimerForUpdate($Process) { $calls.Add('timer closed') }
function Start-Process { $calls.Add('timer started') }
function Get-PublishedFiles([string]$Application) { return $published }

$published = @($appName, $bridgeName, 'chrome/manifest.json', 'chrome/content.js', 'chrome/playback.js', 'chrome/worker.js')

function Assert([bool]$Condition, [string]$Message) { if (!$Condition) { throw "FAILED: $Message" } }

function Set-File([string]$Path, $Content) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    if ($Content -is [byte[]]) { [IO.File]::WriteAllBytes($Path, $Content) } else { [IO.File]::WriteAllText($Path, $Content) }
}

# The same code compiled again: only the time stamp and the module id differ.
function New-Rebuild([byte[]]$Bytes) {
    $copy = [byte[]]$Bytes.Clone()
    $stamp = [BitConverter]::ToInt32($copy, 0x3c) + 8
    $copy[$stamp] = $copy[$stamp] -bxor 0x55
    $text = [Text.Encoding]::GetEncoding(28591).GetString($copy)
    $metadata = $text.IndexOf('BSJB', [StringComparison]::Ordinal)
    $id = $metadata + [BitConverter]::ToInt32($copy, $text.IndexOf("#GUID`0", $metadata, [StringComparison]::Ordinal) - 8)
    for ($index = 0; $index -lt 16; $index++) { $copy[$id + $index] = $copy[$id + $index] -bxor 0x55 }
    return ,$copy
}

function Start-Case([string]$Name, [byte[]]$NewBridge, [string]$NewWorker = 'worker 1') {
    $script:folder = Join-Path $root "$Name/installed"
    $script:scratch = Join-Path $root "$Name/scratch"
    $stage = Join-Path $scratch 'release'
    foreach ($side in @(@($folder, '1', $oldBridge, 'worker 1'), @($stage, '2', $NewBridge, $NewWorker))) {
        # The updater reads the installed version from this file, so it must be a real assembly.
        Set-File (Join-Path $side[0] $appName) ([byte[]]($side[2] + [byte[]]@([int]$side[1])))
        Set-File (Join-Path $side[0] $bridgeName) $side[2]
        Set-File (Join-Path $side[0] 'chrome/manifest.json') "{ `"version`": `"0.4.$($side[1])`", `"name`": `"Timer`" }"
        Set-File (Join-Path $side[0] 'chrome/worker.js') $side[3]
        foreach ($name in 'content.js', 'playback.js') { Set-File (Join-Path $side[0] "chrome/$name") $name }
    }
    $env:SST_UPDATE_FOLDER = $folder
    $calls.Clear()
    $statuses.Clear()
}

function Read-Installed([string]$File) { return [IO.File]::ReadAllText((Join-Path $folder $File)) }
function Test-Updated { return (Get-Sha256 (Join-Path $folder $appName)) -eq (Get-Sha256 (Join-Path $scratch "release/$appName")) }

# Chrome holding the bridge open. On Windows this is the real thing: the
# installed bridge running, waiting for Chrome to say something.
function Open-Bridge {
    $path = Join-Path $folder $bridgeName
    if ([Environment]::OSVersion.Platform -ne 'Win32NT') { return [IO.File]::Open($path, 'Open', 'Read', 'Read') }
    $start = New-Object Diagnostics.ProcessStartInfo $path, 'chrome-extension://hodnfpdhjggjdcpfghhjljpjgkkegoen/'
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $process = [Diagnostics.Process]::Start($start)
    if ($process.WaitForExit(1000)) { throw 'The bridge did not stay open.' }
    return $process
}

function Close-Bridge($Held) {
    if ($Held -is [Diagnostics.Process]) { $Held.StandardInput.Close(); if (!$Held.WaitForExit(5000)) { $Held.Kill() } }
    $Held.Dispose()
}

$oldFolder = $env:SST_UPDATE_FOLDER
try {
    $oldBridge = [IO.File]::ReadAllBytes($Bridge)
    $sameBridge = New-Rebuild $oldBridge
    $newBridge = New-Rebuild $oldBridge
    $newBridge[$newBridge.Length - 600] = $newBridge[$newBridge.Length - 600] -bxor 1

    foreach ($AutomaticToken in '0123456789abcdef0123456789abcdef', '') {
        $mode = if ($AutomaticToken) { 'automatic' } else { 'manual' }

        Start-Case "ordinary-$mode" $sameBridge
        Assert (!(Test-Updated)) 'The case must start with an older timer'
        $held = Open-Bridge
        try { Invoke-Update } finally { Close-Bridge $held }
        Assert (Test-Updated) "An ordinary release must install while Chrome is open ($mode)"
        Assert (($calls -join ', ') -eq 'timer closed, timer started') "The timer must close and reopen once ($mode)"
        Assert ((Read-Installed 'chrome/manifest.json') -match '0\.4\.1') "An unchanged Chrome extension must be left alone ($mode)"
        Assert (!($statuses -match 'reload')) "Nothing to reload when the extension did not change ($mode)"

        Start-Case "bridge-$mode" $newBridge
        $held = Open-Bridge
        $problem = ''
        try { Invoke-Update } catch { $problem = $_.Exception.Message } finally { Close-Bridge $held }
        Assert ($calls.Count -eq 0) "A release that must wait for Chrome must not close the timer ($mode)"
        Assert (!(Test-Updated)) "Nothing may be replaced while waiting for Chrome ($mode)"
        if ($AutomaticToken) { Assert ($statuses[$statuses.Count - 1] -match 'waiting for Chrome') 'The wait must be visible' }
        else { Assert ($problem -eq $closeChrome) 'A parent updating by hand must be told to close Chrome' }
        Invoke-Update
        Assert (Test-Updated) "The waiting release must install once Chrome is closed ($mode)"
        Assert ((Get-Sha256 (Join-Path $folder $bridgeName)) -eq (Get-Sha256 (Join-Path $scratch "release/$bridgeName"))) "A changed bridge must be replaced ($mode)"

        if ($AutomaticToken) {
            Start-Case "extension-$mode" $sameBridge 'worker 2'
            Invoke-Update
            Assert ((Read-Installed 'chrome/worker.js') -eq 'worker 2' -and (Read-Installed 'chrome/manifest.json') -match '0\.4\.2') 'A changed extension must be installed with its new version'
            Assert ($statuses[$statuses.Count - 1] -match 'reload') 'A changed extension must ask for a reload where a parent can see it'
        }
    }
    Write-Host 'PASSED: updates with Chrome open, waiting for Chrome, extension left alone unless it changed'
} finally {
    $env:SST_UPDATE_FOLDER = $oldFolder
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}
