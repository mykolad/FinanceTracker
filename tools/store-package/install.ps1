# Installs the test package next to this file. The Store hasn't signed it, so Windows is told to trust the test certificate that
# came with it, which takes an administrator. Its private key was thrown away when the package was made, so nothing else can be signed with it.
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$name = '53119mykolad.OffworldBudget'
$certificate = "$PSScriptRoot\OffworldBudget-test.cer"
$thumbprint = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificate).Thumbprint
$store = 'Cert:\LocalMachine\TrustedPeople'

function Invoke-AsAdministrator([string]$command) {
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes("`$ErrorActionPreference = 'Stop'; $command"))
    $process = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand', $encoded
    if ($process.ExitCode -ne 0) { throw 'The step that needs an administrator did not work.' }
}

if ($Remove) {
    # What the app kept goes with it, unless it was there before in %LOCALAPPDATA%\Offworld Budget.
    Get-AppxPackage $name | Remove-AppxPackage
    if (Test-Path "$store\$thumbprint") { Invoke-AsAdministrator "Remove-Item '$store\$thumbprint'" }
    'Removed the test version and its certificate.'
    return
}

$architecture = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64') { 'ARM64' } else { 'x64' }
$package = "$PSScriptRoot\OffworldBudget-test-$architecture.msix"
if (Test-Path "$env:LOCALAPPDATA\Offworld Budget") {
    throw "There is data of the app on this PC already, in $env:LOCALAPPDATA\Offworld Budget. Close the app and rename that folder first, so that the test can't touch it."
}
if (-not (Test-Path "$store\$thumbprint")) {
    Invoke-AsAdministrator "Import-Certificate -FilePath '$certificate' -CertStoreLocation '$store'"
}
Add-AppxPackage $package
"Installed for $architecture. Open Offworld Budget from the Start menu."
