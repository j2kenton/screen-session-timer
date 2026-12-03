[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$hostName = 'com.roblox_session_timer.chrome'
$bridge = Join-Path $PSScriptRoot 'bin\ChromeTimerBridge.exe'
if (-not (Test-Path -LiteralPath $bridge)) { throw 'Run build.ps1 before setting up Chrome support.' }

$folder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'RobloxTimerMvp'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$manifestPath = Join-Path $folder ($hostName + '.json')
$manifest = [ordered]@{
    name = $hostName
    description = 'Connects eligible Chrome video playback to Roblox Session Timer.'
    path = $bridge
    type = 'stdio'
    allowed_origins = @('chrome-extension://hodnfpdhjggjdcpfghhjljpjgkkegoen/')
}
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))

$key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\Google\Chrome\NativeMessagingHosts\$hostName")
try { $key.SetValue('', $manifestPath, [Microsoft.Win32.RegistryValueKind]::String) }
finally { $key.Dispose() }

Write-Output (Join-Path $PSScriptRoot 'chrome')
