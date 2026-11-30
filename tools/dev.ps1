# Builds Povestitor into scratch\build and runs test invocations, each killed (by PID) after -Timeout seconds.
# Leaves app\ and any running Povestitor alone. Relative paths in -Runs are relative to the repository root.
#   .\tools\dev.ps1
#   .\tools\dev.ps1 -Runs @(,@('--data','scratch\lib','Samples\The Lighthouse Radio.m4b','--selftest','scratch\self.txt'))
#   .\tools\dev.ps1 -NoBuild -Runs @(,@('--data','scratch\lib','--screenshot','scratch\deck.png'))
param([object[]]$Runs = @(), [int]$Timeout = 90, [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root 'scratch\build'
Set-Location $root

if (-not $NoBuild) {
    $out = dotnet build (Join-Path $root 'src\Povestitor\Povestitor.csproj') -c Release -o $build -v q -nologo 2>&1
    $problems = $out | Select-String -Pattern ': (error|warning) ' | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique
    if ($LASTEXITCODE -ne 0) { $problems | Select-Object -First 25; 'BUILD FAILED'; exit 1 }
    $problems | Select-Object -First 25
    'build ok'
}

foreach ($run in $Runs) {
    $quoted = $run | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    $p = Start-Process -FilePath (Join-Path $build 'Povestitor.exe') -ArgumentList $quoted -WorkingDirectory $root -PassThru
    if (-not $p.WaitForExit($Timeout * 1000)) { $p.Kill(); "TIMEOUT: $($run -join ' ')" } else { "ran: $($run -join ' ')" }
}
