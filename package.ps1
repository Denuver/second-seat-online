# Builds both programs. Most of the C++ comes from the author's release; seatmoat.exe and seatlook.exe need Visual Studio or its Build Tools, the C# parts only what is in Windows.
# Nothing is downloaded and the release is not started. Sunshine and Moonlight are fetched later by the programs themselves, see src\Fetch.cs.
# Certificate: the thumbprint of a code signing certificate in this Windows account. Pfx and PfxPassword: the same in a file. Without them nothing is signed for Windows.
param([Parameter(Mandatory)][string]$Release, [string]$Certificate, [string]$Pfx, [string]$PfxPassword, [switch]$NoTimestamp)
$env:SEAT_CERT = $Certificate; $env:SEAT_PFX = if ($Pfx) { (Resolve-Path -LiteralPath $Pfx).Path }; $env:SEAT_PFX_PASSWORD = $PfxPassword; $env:SEAT_TIME = if ($NoTimestamp) { 'none' }
$ErrorActionPreference = 'Stop'
$sum = 'd5e3caf66c63b4cbd4af5442192c18f64c801fd7c1b86384bda9a3f2d5c83598'  # second-seat v0.1.1, SecondSeatSetup.exe
if ((Get-FileHash -LiteralPath $Release -Algorithm SHA256).Hash -ne $sum) { throw "$Release is not the published file" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dist = Join-Path $PSScriptRoot 'dist'; $zip = Join-Path ([IO.Path]::GetTempPath()) ('seat-dist-' + [guid]::NewGuid().ToString('N') + '.zip')
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
try {
    # Read as data: a reflection-only assembly cannot run.
    $from = [Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Release).Path)).GetManifestResourceStream('dist'); $to = [IO.File]::Create($zip); $from.CopyTo($to); $to.Dispose(); $from.Dispose()
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $dist)
}
finally { Remove-Item -Force $zip -ErrorAction SilentlyContinue }
& "$PSScriptRoot\build.cmd" /managed; if ($LASTEXITCODE) { throw 'build failed' }
Get-Item "$PSScriptRoot\SecondSeatSetup.exe", "$PSScriptRoot\SecondSeatConnect.exe" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } }
