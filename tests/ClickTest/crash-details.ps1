# On GitHub's machine only, where all data is invented: has Windows keep the memory of an app that crashes, and prints
# where it was. A crash there is often never seen again, and the exit code alone doesn't say what happened.
param([switch]$Start)
if (-not $env:GITHUB_ACTIONS) { throw 'This is for GitHub: a memory dump on a PC can hold real payments.' }
$dumps = Join-Path $env:RUNNER_TEMP 'dumps'
if ($Start) {
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\FinanceTracker.App.exe'
    New-Item $key -Force | Out-Null
    Set-ItemProperty $key DumpFolder (New-Item -ItemType Directory $dumps -Force).FullName
    Set-ItemProperty $key DumpType 2 -Type DWord
    exit 0
}

$found = @(Get-ChildItem $dumps -Filter *.dmp -ErrorAction SilentlyContinue)
"$($found.Count) memory dumps."
if (-not $found) { exit 0 }
$cdb = 'C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\cdb.exe'
$env:_NT_SYMBOL_PATH = "srv*$env:RUNNER_TEMP\symbols*https://msdl.microsoft.com/download/symbols"
dotnet tool install dotnet-dump --tool-path "$env:RUNNER_TEMP\tools" | Out-Null
foreach ($dump in $found | Select-Object -First 2) {
    "::group::Native code of $($dump.Name)"
    if (Test-Path $cdb) { & $cdb -z $dump.FullName -c '!analyze -v; .echo ALL THREADS; ~*kn 25; q' 2>&1 | Where-Object { $_ -notmatch 'NatVis|Extension|^\s*$' } }
    else { 'This machine has no debugger.' }
    '::endgroup::'
    "::group::.NET code of $($dump.Name)"
    & "$env:RUNNER_TEMP\tools\dotnet-dump.exe" analyze $dump.FullName -c 'clrstack -all' -c exit 2>&1
    '::endgroup::'
}
# What a tool ended with says nothing about the test.
exit 0
