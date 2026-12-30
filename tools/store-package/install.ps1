# Installs the test package next to this file. The Store hasn't signed it, so Windows is told to trust the test certificate that
# came with it, which takes an administrator. Its private key was thrown away when the package was made, so nothing else can be signed with it.
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$name = '53119mykolad.OffworldBudget'
$certificate = "$PSScriptRoot\OffworldBudget-test.cer"
$own = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificate)
$store = 'Cert:\LocalMachine\TrustedPeople'
# Each package has a certificate of its own, so an earlier one can have left its own here.
$trusted = @(Get-ChildItem $store | Where-Object Subject -eq $own.Subject)
$removeTrusted = ($trusted | ForEach-Object { "Remove-Item '$store\$($_.Thumbprint)'" }) -join '; '

function Invoke-AsAdministrator([string]$command) {
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes("`$ErrorActionPreference = 'Stop'; $command"))
    $process = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand', $encoded
    if ($process.ExitCode -ne 0) { throw 'The step that needs an administrator did not work.' }
}

if ($Remove) {
    # What the app kept goes with it, unless it was there before in %LOCALAPPDATA%\Offworld Budget.
    # The version from the Store has the same name, and its data is the user's own: it stays.
    Get-AppxPackage $name | Where-Object { $_.SignatureKind -ne 'Store' } | Remove-AppxPackage
    if ($trusted) { Invoke-AsAdministrator $removeTrusted }
    if (Get-AppxPackage $name) { 'The version from the Store is installed and was left alone. The test certificate is removed.' }
    else { 'Removed the test version and its certificate.' }
    return
}

$architecture = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64') { 'ARM64' } else { 'x64' }
$package = "$PSScriptRoot\OffworldBudget-test-$architecture.msix"
if (Get-AppxPackage $name | Where-Object { $_.SignatureKind -eq 'Store' }) {
    throw 'The version from the Store is installed on this PC. The test version would take its place, so it was not installed.'
}
if (Test-Path "$env:LOCALAPPDATA\Offworld Budget") {
    throw "There is data of the app on this PC already, in $env:LOCALAPPDATA\Offworld Budget. Close the app and rename that folder first, so that the test can't touch it."
}
$installed = Get-AppxPackage $name
if ($installed -and (Get-Process FinanceTracker.App -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$($installed.InstallLocation)\*" })) {
    throw 'Offworld Budget is open. Close it first, then run this again.'
}
if ($trusted.Thumbprint -notcontains $own.Thumbprint) {
    # A folder can have an apostrophe in its name, as in O'Neil.
    $quoted = [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($certificate)
    Invoke-AsAdministrator "$(if ($trusted) { "$removeTrusted; " })Import-Certificate -FilePath '$quoted' -CertStoreLocation '$store'"
}
# Over an earlier test version this is an update, which keeps its data.
Add-AppxPackage $package
"Installed for $architecture. Open Offworld Budget from the Start menu."
