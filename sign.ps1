# Two different signatures.
#   update  our own: the friend's program takes a new version of itself only with it. The key is made once and stays in the key store of this Windows account.
#   Windows: only with a code signing certificate, given to package.ps1. It removes the warning about an unknown publisher.
param([ValidateSet('key', 'files', 'setup')][string]$What)
$ErrorActionPreference = 'Stop'; Add-Type -AssemblyName System.Core
function Get-UpdateKey {
    $name = 'SecondSeat update'
    if ([Security.Cryptography.CngKey]::Exists($name)) { return [Security.Cryptography.CngKey]::Open($name) }
    $p = New-Object Security.Cryptography.CngKeyCreationParameters; $p.KeyUsage = [Security.Cryptography.CngKeyUsages]::Signing; $p.ExportPolicy = [Security.Cryptography.CngExportPolicies]::None
    [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $name, $p)
}
function Set-WindowsSignature([string[]]$Files) {
    if (-not $env:SEAT_CERT -and -not $env:SEAT_PFX) { return }
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName; if (-not $tool) { throw 'signtool.exe is not here, it comes with the Windows SDK' }
    $with = if ($env:SEAT_CERT) { '/sha1', $env:SEAT_CERT } else { '/f', $env:SEAT_PFX, '/p', $env:SEAT_PFX_PASSWORD }
    $time = if ($env:SEAT_TIME -eq 'none') { @() } else { '/tr', 'http://timestamp.digicert.com', '/td', 'sha256' }
    & $tool sign /q /fd sha256 @with @time /d 'Second seat' @Files; if ($LASTEXITCODE) { throw 'signtool failed' }
}
$dist = Join-Path $PSScriptRoot 'dist'; $friend = Join-Path $PSScriptRoot 'SecondSeatConnect.exe'
if ($What -eq 'key') { $public = [Convert]::ToBase64String((Get-UpdateKey).Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)); [IO.File]::WriteAllText("$PSScriptRoot\src\UpdateKey.cs", "// Made by sign.ps1: the public half of the key that signs new versions of the friend's program.`r`nstatic class UpdateKey { public const string Public = `"$public`"; }`r`n") }
if ($What -eq 'files') {
    Set-WindowsSignature "$dist\Seat.exe", "$dist\Setup.exe", "$dist\seatmoat.exe", "$dist\seatlook.exe", $friend
    Copy-Item $friend "$dist\SecondSeatConnect.exe"; $e = New-Object Security.Cryptography.ECDsaCng (Get-UpdateKey); $e.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256; [IO.File]::WriteAllBytes("$dist\SecondSeatConnect.sig", $e.SignData([IO.File]::ReadAllBytes($friend)))
}
if ($What -eq 'setup') { Set-WindowsSignature (Join-Path $PSScriptRoot 'SecondSeatSetup.exe') }
