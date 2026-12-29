# After a build of both packages: puts them in artifacts\upload as they are for Partner Center, and signed copies in artifacts\test
# with what it takes to install them. The certificate is made here for this one time.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$upload = (New-Item -ItemType Directory "$root\artifacts\upload" -Force).FullName
$test = (New-Item -ItemType Directory "$root\artifacts\test" -Force).FullName
$publisher = ([xml](Get-Content "$root\src\FinanceTracker.App\Package.appxmanifest")).Package.Identity.Publisher

$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
if (-not $signtool) { throw 'There is no signtool here.' }
$certificate = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature -FriendlyName 'Offworld Budget test' `
    -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddDays(60) `
    -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
try {
    foreach ($platform in 'x64', 'ARM64') {
        $made = @(Get-ChildItem "$root\artifacts\store" -Recurse -Filter "*_$platform.msix")
        if ($made.Count -ne 1) { throw "Expected one package for $platform and found $($made.Count)." }
        Copy-Item $made[0].FullName "$upload\OffworldBudget-$platform.msix"
        Copy-Item $made[0].FullName "$test\OffworldBudget-test-$platform.msix"
        & $signtool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint "$test\OffworldBudget-test-$platform.msix"
        if ($LASTEXITCODE) { throw "Signing for $platform did not work." }
        '{0}: {1:0} MB' -f $platform, ($made[0].Length / 1MB)
    }
    $null = Export-Certificate -Cert $certificate -FilePath "$test\OffworldBudget-test.cer"
}
finally {
    Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
}
Copy-Item "$PSScriptRoot\install.ps1" $test
