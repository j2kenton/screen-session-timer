param([switch]$BuildFromSource, [ValidatePattern('^[a-f0-9]{32}$')][string]$AutomaticToken)

$ErrorActionPreference = 'Stop'
$appName = 'Screen Session Timer.exe'
$updaterName = 'Update Screen Session Timer.exe'
$assetName = 'Screen-Session-Timer-Windows-x64.zip'
$bridgeName = 'bin/ChromeTimerBridge.exe'
$repository = 'j2kenton/screen-session-timer'
$closeChrome = 'Exit Chrome so the updater can replace its bridge, then try again.'
$scratch = if ($BuildFromSource) {
    Join-Path ([IO.Path]::GetTempPath()) ('ScreenSessionTimer-' + [Guid]::NewGuid().ToString('N'))
} else { $PSScriptRoot }

# Record every update-check outcome where a parent can find it: the usage
# log (events.log) and update-status.txt, which the control panel shows
# next to the installed version. A check that finds nothing newer, waits,
# or fails must not look like nothing happened.
function Write-UpdateStatus([string]$Message) {
    $folder = Join-Path $env:LOCALAPPDATA 'RobloxTimerMvp'
    if (!(Test-Path -LiteralPath $folder)) { return }
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $Message"
    try { [IO.File]::WriteAllText((Join-Path $folder 'update-status.txt'), $line) } catch { }
    try { Add-Content -LiteralPath (Join-Path $folder 'events.log') -Value $line } catch { }
}

function Copy-UpdateFile([string]$Source, [string]$Target) {
    $parent = [IO.Path]::GetDirectoryName($Target)
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    $pending = Join-Path $parent ('.sst-update-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::Copy($Source, $pending)
        if ([IO.File]::Exists($Target)) { [IO.File]::Replace($pending, $Target, [NullString]::Value) }
        else { [IO.File]::Move($pending, $Target) }
    } finally { [IO.File]::Delete($pending) }
}

function Save-CurrentFiles([string]$Folder, [string[]]$Files) {
    $backup = Join-Path $scratch 'backup'
    foreach ($file in $Files) {
        $source = Join-Path $Folder $file
        if (![IO.File]::Exists($source)) { continue }
        $dest = Join-Path $backup $file
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
        [IO.File]::Copy($source, $dest)
    }
}

function Restore-CurrentFiles([string]$Folder, [string[]]$Files) {
    $backup = Join-Path $scratch 'backup'
    foreach ($file in $Files) {
        $source = Join-Path $backup $file
        $target = Join-Path $Folder $file
        if ([IO.File]::Exists($source)) { Copy-UpdateFile $source $target }
        else { [IO.File]::Delete($target) }
    }
}

function Get-RunningTimer([string]$Application, [switch]$ThisCopyOnly) {
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $copies = @(Get-Process -Name 'Screen Session Timer' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session })
    $matching = @($copies | Where-Object { $_.Path -eq $Application })
    if (!$ThisCopyOnly -and $copies.Count -ne $matching.Count) {
        throw 'A timer from a different folder is open. Use the updater in that folder or exit that copy first.'
    }
    return $matching
}

function Stop-TimerForUpdate([Diagnostics.Process]$Process) {
    if ($Process.HasExited) { return }
    $name = if ($AutomaticToken) { 'Local\ScreenSessionTimer.AutoUpdate.' + $AutomaticToken }
        else { 'Local\ScreenSessionTimer.Update.' + $Process.Id }
    $request = $null
    $denied = $null
    try {
        if (![Threading.EventWaitHandle]::TryOpenExisting($name, [ref]$request) -or
            ![Threading.EventWaitHandle]::TryOpenExisting($name + '.Declined', [ref]$denied)) {
            throw 'This older timer cannot accept update requests. Exit it from the tray once, then run the updater again.'
        }
        if (!$AutomaticToken) {
            Write-Host 'Enter the parent PIN in the timer window to approve the update.'
            # When Windows permits a handoff, let the timer activate its approval window.
            try {
                if (!('ScreenSessionTimer.UpdateFocus' -as [type])) {
                    Add-Type -Namespace ScreenSessionTimer -Name UpdateFocus -MemberDefinition @'
[DllImport("user32.dll")]
public static extern bool AllowSetForegroundWindow(int processId);
'@
                }
                $null = [ScreenSessionTimer.UpdateFocus]::AllowSetForegroundWindow($Process.Id)
            } catch { Write-Verbose 'The timer will request focus from its approval window.' }
        }
        $null = $request.Set()
        $elapsed = [Diagnostics.Stopwatch]::StartNew()
        while (!$Process.HasExited) {
            if ($denied.WaitOne(250)) { throw [OperationCanceledException]::new('The timer stayed open. The update was cancelled.') }
            if ($AutomaticToken -and $elapsed.Elapsed.TotalSeconds -ge 30) {
                throw [OperationCanceledException]::new('The timer did not accept the automatic update request.')
            }
        }
    } finally {
        if ($request) { $request.Dispose() }
        if ($denied) { $denied.Dispose() }
    }
}

function Get-Sha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $algorithm.Dispose() }
}

function Get-PublishedFiles([string]$Application) {
    Write-Host 'Checking for the latest Windows release...'
    Write-UpdateStatus 'Update check started.'
    $headers = @{ 'User-Agent' = 'Screen Session Timer Windows Updater'; Accept = 'application/vnd.github+json' }
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers -TimeoutSec 45
    if ($AutomaticToken) {
        if ($release.tag_name -notmatch '^v(\d+\.\d+\.\d+)$') { throw 'The Windows release needs a numeric version tag.' }
        $releaseVersion = [version]($Matches[1] + '.0')
        if ($releaseVersion -le [Reflection.AssemblyName]::GetAssemblyName($Application).Version) {
            Write-UpdateStatus "Up to date: installed $([Reflection.AssemblyName]::GetAssemblyName($Application).Version.ToString(3)), latest release $($release.tag_name) is not newer."
            return
        }
    }
    $asset = @($release.assets | Where-Object { $_.name -eq $assetName })
    if ($asset.Count -ne 1 -or $asset[0].digest -notmatch '^sha256:([0-9a-f]{64})$' -or
        $asset[0].browser_download_url -notmatch '^https://github\.com/j2kenton/screen-session-timer/releases/download/[^/]+/Screen-Session-Timer-Windows-x64\.zip$') {
        throw 'GitHub did not provide a verifiable Windows ZIP.'
    }
    $expected = $asset[0].digest.Substring(7)
    $zip = Join-Path $scratch 'release.zip'
    Invoke-WebRequest -UseBasicParsing -Uri $asset[0].browser_download_url -OutFile $zip -TimeoutSec 90
    if ((Get-Sha256 $zip) -ine $expected) {
        throw 'The downloaded ZIP did not match the checksum published by GitHub.'
    }
    Write-UpdateStatus "Downloaded release $($release.tag_name)."

    $files = @($appName, $updaterName, 'Set Up Chrome.exe', 'Start here.txt', 'LICENSE',
        $bridgeName, 'chrome/manifest.json', 'chrome/content.js', 'chrome/playback.js', 'chrome/worker.js')
    $stage = Join-Path $scratch 'release'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($file in $files) {
            $entry = $archive.GetEntry($file)
            if (!$entry) { throw "The latest Windows ZIP is missing $file. Download and extract it manually to update." }
            $target = Join-Path $stage $file
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
        }
    } finally { $archive.Dispose() }
    return $files
}

# Every release rebuilds the Chrome bridge, and the compiler gives each build
# its own time stamp and id, so identical code still differs in a few bytes.
# Leave those out: otherwise every release would replace a file that Chrome
# keeps open, and none could install until Chrome was closed.
function Get-BridgeHash([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $latin = [Text.Encoding]::GetEncoding(28591).GetString($bytes)
    $metadata = $latin.IndexOf('BSJB', [StringComparison]::Ordinal)
    $guids = if ($metadata -ge 0) { $latin.IndexOf("#GUID`0", $metadata, [StringComparison]::Ordinal) } else { -1 }
    if ($guids -ge 8) {
        $id = $metadata + [BitConverter]::ToInt32($bytes, $guids - 8)
        $stamp = [BitConverter]::ToInt32($bytes, 0x3c) + 8
        if ($id -gt 0 -and $id + 16 -le $bytes.Length -and $stamp -gt 0 -and $stamp + 4 -le $bytes.Length) {
            [Array]::Clear($bytes, $id, 16)
            [Array]::Clear($bytes, $stamp, 4)
        }
    }
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($bytes)) }
    finally { $algorithm.Dispose() }
}

# The files this release really changes. A release that leaves the Chrome
# extension and its bridge alone must not touch them, even though it carries a
# new build of one and a new version number in the other.
function Select-ChangedFiles([string]$Stage, [string]$Folder, [string[]]$Files) {
    $changed = @($Files | Where-Object {
        $source = Join-Path $Stage $_
        $target = Join-Path $Folder $_
        if ($_ -eq $bridgeName -and [IO.File]::Exists($target)) { (Get-BridgeHash $source) -ne (Get-BridgeHash $target) }
        else { Test-Changed $source $target }
    })
    $extension = @($changed | Where-Object { $_ -like 'chrome/*' })
    if ($extension.Count -eq 1 -and $extension[0] -eq 'chrome/manifest.json') {
        $target = Join-Path $Folder $extension[0]
        if ([IO.File]::Exists($target)) {
            $version = '"version"\s*:\s*"[^"]*"'
            $new = [IO.File]::ReadAllText((Join-Path $Stage $extension[0])) -replace $version
            $old = [IO.File]::ReadAllText($target) -replace $version
            if ($new -ceq $old) { $changed = @($changed | Where-Object { $_ -ne $extension[0] }) }
        }
    }
    return $changed
}

function Test-InUse([string]$Path) {
    if (![IO.File]::Exists($Path)) { return $false }
    try { [IO.File]::Open($Path, 'Open', 'ReadWrite', 'None').Dispose(); return $false }
    catch [IO.IOException] { return $true }
}

function Install-PublishedFiles([string]$Folder, [string[]]$Files) {
    $stage = Join-Path $scratch 'release'
    foreach ($file in $Files) {
        $target = Join-Path $Folder $file
        if (Test-InUse $target) {
            if ($file -eq $bridgeName) { throw $closeChrome }
            throw "Could not replace $file. Close the app using it, then try again."
        }
    }
    Save-CurrentFiles $Folder $Files
    $applied = @()
    try {
        foreach ($file in $Files) {
            Copy-UpdateFile (Join-Path $stage $file) (Join-Path $Folder $file)
            $applied += $file
        }
    } catch {
        Restore-CurrentFiles $Folder $applied
        throw
    }
}

function Update-Clone([string]$Root, [string]$Folder, [switch]$BuildOnly, [string]$Revision, [string]$ExpectedHead) {
    $files = @($appName, $updaterName, 'ChromeTimerBridge.exe', 'chrome-bridge-build.txt', 'chrome-extension-build.txt')
    Save-CurrentFiles $Folder $files
    $advanced = $false
    try {
        if ($Revision) {
            $dirty = @(git -C $Root status --porcelain)
            if ($LASTEXITCODE -or $dirty.Count) { throw 'The checkout changed while checking for an automatic update.' }
            $current = git -C $Root rev-parse HEAD
            if ($LASTEXITCODE -or $current -ne $ExpectedHead) { throw 'The checkout moved while checking for an automatic update.' }
            & git -C $Root merge --ff-only $Revision
            if ($LASTEXITCODE) { throw 'Git could not apply the automatic update.' }
            $advanced = $true
            & (Join-Path $Root 'build.ps1')
        }
        elseif ($BuildOnly) { & (Join-Path $Root 'build.ps1') }
        else { & (Join-Path $Root 'update.ps1') -NoStart }
    }
    catch {
        if ($advanced -and (git -C $Root rev-parse HEAD) -eq $Revision) {
            & git -C $Root reset --keep $ExpectedHead
        }
        $backup = Join-Path $scratch 'backup'
        $changed = @($files | Where-Object { Test-Changed (Join-Path $backup $_) (Join-Path $Folder $_) })
        Restore-CurrentFiles $Folder $changed
        throw
    }
}

function Invoke-SourceBuild([string]$Root) {
    $folder = Join-Path $Root 'bin'
    $application = Join-Path $folder $appName
    $running = @(Get-RunningTimer $application -ThisCopyOnly)
    if ($running.Count -gt 1) { throw 'More than one timer is open from this folder. Exit all but one, then try again.' }
    if (!$running.Count) {
        & (Join-Path $Root 'build.ps1')
        return
    }

    try { Stop-TimerForUpdate $running[0] }
    catch [OperationCanceledException] {
        throw [OperationCanceledException]::new('Build cancelled. Screen Session Timer is still running.')
    }
    try { Update-Clone $Root $folder -BuildOnly }
    finally {
        if ([IO.File]::Exists($application)) {
            try {
                Start-Process -FilePath $application -WorkingDirectory $folder -WindowStyle Normal
                Write-Host 'Screen Session Timer restarted.'
            } catch {
                Write-Warning ('The timer could not be restarted. Open Screen Session Timer.exe from bin. ' + $_.Exception.Message)
            }
        }
    }
}

function Test-Changed([string]$Source, [string]$Target) {
    if (![IO.File]::Exists($Source)) { return [IO.File]::Exists($Target) }
    if (![IO.File]::Exists($Target)) { return $true }
    return (Get-Sha256 $Source) -ne (Get-Sha256 $Target)
}

function Get-OfficialRevision([string]$Root, [string]$Current) {
    $branch = git -C $Root symbolic-ref --quiet --short HEAD
    if ($LASTEXITCODE -or $branch -ne 'master') { return }
    $origin = git -C $Root remote get-url origin
    if ($LASTEXITCODE -or $origin -notin @("https://github.com/$repository.git", "https://github.com/$repository")) { return }
    & git -C $Root -c http.lowSpeedLimit=1 -c http.lowSpeedTime=30 -c credential.interactive=never fetch --quiet --no-tags "https://github.com/$repository.git" refs/heads/master
    if ($LASTEXITCODE) { throw 'Could not check the official source branch.' }
    $revision = git -C $Root rev-parse FETCH_HEAD
    if ($LASTEXITCODE -or $revision -eq $Current) { return }
    & git -C $Root merge-base --is-ancestor $Current $revision
    if ($LASTEXITCODE -eq 0) { $revision }
}

function Invoke-Update {
    $folder = $env:SST_UPDATE_FOLDER
    $application = Join-Path $folder $appName
    $parent = [IO.Path]::GetDirectoryName($folder)
    $clone = $parent -and (Split-Path $folder -Leaf) -eq 'bin' -and
        (Test-Path -LiteralPath (Join-Path $parent '.git')) -and (Test-Path -LiteralPath (Join-Path $parent 'update.ps1'))
    if (![IO.File]::Exists($application)) { throw "Put the updater in the same folder as $appName." }
    if ($clone) {
        $dirty = @(git -C $parent status --porcelain)
        if ($LASTEXITCODE -ne 0) { throw 'Git could not read this checkout.' }
        if ($dirty.Count) { throw 'This checkout has local changes. Commit or stash them before updating.' }
        if ($AutomaticToken) {
            $expectedHead = git -C $parent rev-parse HEAD
            if ($LASTEXITCODE) { throw 'Git could not read the current revision.' }
            $revision = Get-OfficialRevision $parent $expectedHead
            if (!$revision) { Write-UpdateStatus 'Up to date: this checkout is at the latest official revision.'; return }
        }
    } else {
        $stage = Join-Path $scratch 'release'
        $published = @(Get-PublishedFiles $application)
        if (!$published.Count) { return }
        $files = @(Select-ChangedFiles $stage $folder $published)
        if (!$files.Count) {
            Write-Host 'Screen Session Timer is already up to date.'
            Write-UpdateStatus 'Up to date: the latest release matches the installed files.'
            return
        }
    }

    # Find out before the timer closes. Closing it first meant that, with Chrome
    # open, it was stopped and reopened again and again without ever updating.
    if (!$clone -and $files -contains $bridgeName -and (Test-InUse (Join-Path $folder $bridgeName))) {
        if (!$AutomaticToken) { throw $closeChrome }
        Write-UpdateStatus 'An update is waiting for Chrome to be closed.'
        return
    }

    $running = @(Get-RunningTimer $application)
    if ($AutomaticToken -and !$running.Count) { return }
    if ($running.Count -gt 1) { throw 'More than one timer is open from this folder. Exit all but one, then try again.' }
    if ($running.Count) { Stop-TimerForUpdate $running[0] }
    $extensionChanged = $false
    try {
        if ($clone) {
            $stamp = Join-Path $folder 'chrome-extension-build.txt'
            $before = if ([IO.File]::Exists($stamp)) { [IO.File]::ReadAllText($stamp) }
            Update-Clone $parent $folder -Revision $revision -ExpectedHead $expectedHead
            $extensionChanged = $before -cne [IO.File]::ReadAllText($stamp)
        } else {
            Install-PublishedFiles $folder $files
            $extensionChanged = @($files | Where-Object { $_ -like 'chrome/*' }).Count -gt 0
        }
    } catch {
        $updateError = $_
        if ($running.Count -and [IO.File]::Exists($application)) {
            try { Start-Process -FilePath $application -WorkingDirectory $folder -WindowStyle Normal }
            catch { Write-Host ('The previous timer could not be restarted. ' + $_.Exception.Message) -ForegroundColor Red }
        }
        throw $updateError
    }
    Start-Process -FilePath $application -WorkingDirectory $folder -WindowStyle Normal
    Write-Host 'Screen Session Timer has been updated and restarted.'
    Write-UpdateStatus "Update installed and the timer restarted (version $([Reflection.AssemblyName]::GetAssemblyName($application).Version.ToString(3)))."
    if ($extensionChanged) {
        # Chrome keeps running the old extension, and an automatic update has no
        # window to say so in. The log and control panel are where a parent looks.
        if ($AutomaticToken) {
            Write-UpdateStatus 'Updated, and the Chrome extension changed: reload it at chrome://extensions, then refresh open videos.'
        }
        if (!$clone) { Write-Host 'If you use Chrome playback, reload Screen Session Timer at chrome://extensions and refresh your open video tabs.' }
        if (!$AutomaticToken -and ![Console]::IsInputRedirected) { $null = Read-Host 'Press Enter to close' }
    }
}

$guard = $null
$ownsGuard = $false
try {
    if ($AutomaticToken) { $env:GIT_TERMINAL_PROMPT = '0' }
    if (!$BuildFromSource) {
        $launcher = Get-Process -Id ([int]$env:SST_UPDATE_LAUNCHER_PID) -ErrorAction SilentlyContinue
        if ($launcher) { $launcher.WaitForExit() }
    }
    $guard = [Threading.Mutex]::new($false, 'Local\ScreenSessionTimer.Updater')
    try { $ownsGuard = $guard.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $ownsGuard = $true }
    if (!$ownsGuard) { throw 'An update is already running.' }
    if ($BuildFromSource) { Invoke-SourceBuild (Split-Path $PSScriptRoot -Parent) }
    else { Invoke-Update }
} catch {
    if ($BuildFromSource -and $_.Exception -is [OperationCanceledException]) {
        Write-Host $_.Exception.Message
        exit 2
    }
    Write-Host $_.Exception.Message -ForegroundColor Red
    if (!$BuildFromSource) { Write-UpdateStatus "Update check failed: $($_.Exception.Message)" }
    if (!$AutomaticToken -and !$BuildFromSource -and ![Console]::IsInputRedirected) { $null = Read-Host 'Press Enter to close' }
    exit 1
} finally {
    if ($ownsGuard) { $guard.ReleaseMutex() }
    if ($guard) { $guard.Dispose() }
    $expectedParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    $directory = [IO.Path]::GetFullPath($scratch)
    if ($directory.StartsWith($expectedParent, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($directory) -match '^ScreenSessionTimer-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $directory -Recurse -Force -ErrorAction SilentlyContinue
    }
}
