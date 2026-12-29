# On a machine of GitHub's: installs the test package as a user would, opens it from the Start menu's entry, and looks whether it
# runs as an installed app, keeps its data in its own place, takes a crash and goes away without leaving anything.
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for a machine that is thrown away: this removes the app and its data.' }

$family = '53119mykolad.OffworldBudget_brc5zbkqaxtwe'
$private = "$env:LOCALAPPDATA\Packages\$family\LocalCache\Local\Offworld Budget"
function Apps([string]$argument) {
    @(Get-CimInstance Win32_Process -Filter "Name = 'FinanceTracker.App.exe'" | Where-Object {
        if ($argument) { $_.CommandLine -match $argument } else { $_.CommandLine -notmatch ' --\w' }
    })
}
function Wait-Until([string]$what, [scriptblock]$condition, [int]$seconds = 60) {
    $until = (Get-Date).AddSeconds($seconds)
    while (-not (& $condition)) {
        if ((Get-Date) -gt $until) {
            Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-10) } -MaxEvents 5 -ErrorAction SilentlyContinue | Format-List TimeCreated, ProviderName, Message | Out-Host
            throw "It didn't happen: $what"
        }
        Start-Sleep -Milliseconds 500
    }
    "OK: $what"
}

& "$Folder\install.ps1"
$package = Get-AppxPackage 53119mykolad.OffworldBudget
if ($package.PackageFamilyName -ne $family) { throw "Another family: $($package.PackageFamilyName)" }
"Installed $($package.PackageFullName)"

Start-Process "shell:AppsFolder\$family!App"
Wait-Until 'the app opens its window' { (Apps) -and (Get-Process -Id @(Apps)[0].ProcessId).MainWindowHandle -ne 0 }
Wait-Until 'its data is in its own place' { Test-Path "$private\data.db" }
Wait-Until 'the process that watches it runs' { Apps '--watch' }
if (-not @(Apps)[0].ExecutablePath.StartsWith($package.InstallLocation)) { throw 'It runs from somewhere else.' }

# It opens again only when it ran for a minute.
Start-Sleep -Seconds 65
$first = @(Apps)[0].ProcessId
if (-not $first) { throw 'It closed by itself.' }
Add-Type -Namespace Native -Name Crash -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int id);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateProcess(IntPtr process, uint code);
'@
$handle = [Native.Crash]::OpenProcess(1, $false, $first)
# The code of a memory error.
if (-not [Native.Crash]::TerminateProcess($handle, [uint32]3221225477)) { throw 'It could not be stopped.' }
Wait-Until 'it opens again after a crash' { $now = @(Apps); $now -and $now[0].ProcessId -ne $first -and (Get-Process -Id $now[0].ProcessId).MainWindowHandle -ne 0 }

$null = (Get-Process -Id @(Apps)[0].ProcessId).CloseMainWindow()
Wait-Until 'it closes, with everything it started' { -not (Get-Process FinanceTracker.App -ErrorAction SilentlyContinue) }

& "$Folder\install.ps1" -Remove
if (Get-AppxPackage 53119mykolad.OffworldBudget) { throw 'It is still installed.' }
if (Test-Path "$env:LOCALAPPDATA\Offworld Budget") { throw 'Something is left in the usual folder.' }
Wait-Until 'its data went with it' { -not (Test-Path "$private\data.db") }
