# Uses the Windows app at random, with invented statements and data folders of its own, and fails when it crashes or
# shows an error. Build the app first: dotnet build src\FinanceTracker.App
param(
    # One app for each, at the same time. The same seed picks the same way.
    [int[]]$Seeds = @(1, 2, 3),
    [int]$Seconds = 120
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$exe = (Get-ChildItem "$root\src\FinanceTracker.App\bin\Debug" -Recurse -Filter FinanceTracker.App.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$work = Join-Path ([IO.Path]::GetTempPath()) "offworld-clicks-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$statements = (New-Item -ItemType Directory "$work\statements").FullName

# Two years of an account at SEB, in the layout of its export, next to the short ones the tests use.
Copy-Item "$root\tests\FinanceTracker.Tests\Fixtures\*.csv", "$root\tests\FinanceTracker.Tests\Fixtures\*-08.xml" $statements
$random = [Random]::new(1)
$shops = 'LIDL EESTI', 'RIMI', 'CIRCLE K', 'NETFLIX.COM', 'QUIBBLE 1', 'QUIBBLE 2', 'APOTHEKA', 'WOLT', 'IKEA', 'BOLT.EU', 'EXAMPLE CINEMA', 'EXAMPLE CAFE'
$number = 0
$lines = @('"Account";"Document No.";"Date";"Beneficiary''s account";"Beneficiary''s name";"Beneficiary''s bank code";"Type";"(D/C)";"Amount";"Reference number";"Archive ID";"Description";"Fee";"Currency";"Personal code or register code"')
function Line($date, $name, $sign, $cents, $text) {
    $script:number++
    $amount = '{0},{1:00}' -f [Math]::Floor($cents / 100), ($cents % 100)
    '"EE000000000000000001";"{0}";"{1:dd\.MM\.yyyy}";"";"{2}";"";"MK";"{3}";"{4}";"";"C{0:0000000000}";"{5}";"0,00";"EUR";""' -f $script:number, $date, $name, $sign, $amount, $text
}
for ($month = -24; $month -lt 0; $month++) {
    $first = (Get-Date -Day 1).Date.AddMonths($month)
    $lines += Line $first.AddDays(4) 'Example Employer OU' 'C' 250000 'Salary'
    $lines += Line $first.AddDays(9) 'EXAMPLE GYM' 'D' 3990 'Membership'
    for ($i = 0; $i -lt 30; $i++) {
        $shop = $shops[$random.Next($shops.Count)]
        $lines += Line $first.AddDays($random.Next(28)) $shop 'D' $random.Next(150, 12000) "$shop card payment"
    }
}
[IO.File]::WriteAllText("$statements\clicks.csv", ($lines -join "`r`n") + "`r`n")

# The app suggests OneDrive for its sync folder, and a trial exports to Documents: neither may be the real one.
$changed = 'FINANCETRACKER_DATA_FOLDER', 'FINANCETRACKER_CAPTURE', 'FINANCETRACKER_SIMULATE_TRIAL', 'OneDrive', 'OneDriveConsumer', 'OneDriveCommercial'
$before = @{}
foreach ($name in $changed) { $before[$name] = [Environment]::GetEnvironmentVariable($name) }
Remove-Item Env:FINANCETRACKER_SIMULATE_TRIAL, Env:OneDriveConsumer, Env:OneDriveCommercial -ErrorAction SilentlyContinue

$runs = foreach ($seed in $Seeds) {
    $data = (New-Item -ItemType Directory "$work\$seed").FullName
    $env:FINANCETRACKER_DATA_FOLDER = $data
    $env:OneDrive = (New-Item -ItemType Directory "$data\OneDrive").FullName
    $env:FINANCETRACKER_CAPTURE = "wait 2000;click $seed $Seconds $statements;quit"
    $app = Start-Process $exe -PassThru
    $null = $app.Handle   # Or there is no exit code later.
    [pscustomobject]@{ Seed = $seed; Data = $data; App = $app }
}
foreach ($name in $changed) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }

$until = (Get-Date).AddSeconds($Seconds + 60)
$hasFailed = $false
foreach ($run in $runs) {
    $ended = $run.App.WaitForExit([Math]::Max(0, [int]($until - (Get-Date)).TotalMilliseconds))
    if (-not $ended) { $run.App.Kill() }
    $clicks = @(Get-Content "$($run.Data)\clicks.txt" -ErrorAction SilentlyContinue)
    $errors = @(Get-Content "$($run.Data)\errors.txt" -ErrorAction SilentlyContinue)
    $problem = if (-not $ended) { 'it hung' }
        elseif ($run.App.ExitCode -ne 0) { 'it crashed with 0x{0:X8}' -f $run.App.ExitCode }
        elseif ($errors) { 'it showed an error' }
        elseif (-not ($clicks -match 'done after')) { 'the test itself stopped' }
    if ($problem) {
        $hasFailed = $true
        "Seed $($run.Seed) failed: $problem. The last of what it did:"
        $clicks | Select-Object -Last 25
        # What came before each error, when that was earlier.
        $clicks | Select-Object -SkipLast 25 | Select-String '^\S+ error ' -Context 12, 0 | Select-Object -First 3 | ForEach-Object { '...'; $_.Context.PreContext; $_.Line }
        $errors
        Get-Content "$($run.Data)\capture-error.txt" -ErrorAction SilentlyContinue
    }
    else { "Seed $($run.Seed): $($clicks[-1])" }
}
if ($hasFailed) {
    "The rest is in $work"
    exit 1
}
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
