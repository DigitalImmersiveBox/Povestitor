# Makes a release of Povestitor in dist\:
#   Povestitor-<version>-portable.zip  the program folder (keeps its library next to itself; no install needed)
#   Povestitor-<version>-setup.exe     an installer, when Inno Setup 6 is installed (per user, no administrator rights)
# Neither contains a library or the Whisper model: the program downloads the model when the listener asks for it.
#
# Code signing (so Windows SmartScreen doesn't warn "unknown publisher") needs a code-signing certificate in the
# certificate store. Pass its thumbprint to sign the program and the installer:
#   .\release.ps1 -CertificateThumbprint 0123ABCD...
#
# -Version 1.1.42 stamps that version instead of the .csproj's (the GitHub release workflow passes one per push).
param([string]$CertificateThumbprint, [string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Version) {
    [xml]$project = Get-Content (Join-Path $root 'src\Povestitor\Povestitor.csproj')
    $Version = ($project.Project.PropertyGroup | Where-Object Version | Select-Object -First 1).Version
}
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'Povestitor'

Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root 'src\Povestitor\Povestitor.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=none -p:Version=$Version -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $out
Copy-Item (Join-Path $root 'Samples') (Join-Path $out 'Samples') -Recurse

function Sign($file) {
    if (-not $CertificateThumbprint) { return }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
    if (-not $signtool) { throw 'signtool.exe not found (it comes with the Windows SDK).' }
    & $signtool.FullName sign /sha1 $CertificateThumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $file
    if ($LASTEXITCODE -ne 0) { throw "Signing $file failed." }
}
Sign (Join-Path $out 'Povestitor.exe')

$zip = Join-Path $dist "Povestitor-$version-portable.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path $out -DestinationPath $zip
"Portable: $zip"

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc "/DAppVersion=$version" "/DSourceDir=$out" (Join-Path $root 'installer\Povestitor.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
    $setup = Join-Path $dist "Povestitor-$version-setup.exe"
    Sign $setup
    "Installer: $setup"
} else {
    'Inno Setup 6 is not installed, so no installer was made (the portable zip works without one).'
}
