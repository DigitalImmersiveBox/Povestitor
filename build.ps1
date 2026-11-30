# Rebuilds Povestitor from src\Povestitor into the app folder.
# The app's Data folder (library, positions, bookmarks, covers) is left untouched.
# Close Povestitor before running this.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

if (Get-Process Povestitor -ErrorAction SilentlyContinue) {
    throw 'Povestitor is running. Close it first, then run this script again.'
}

dotnet publish (Join-Path $root 'src\Povestitor\Povestitor.csproj') `
    -c Release -r win-x64 --self-contained true -p:DebugType=none `
    -o (Join-Path $root 'app') --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

"Built $(Join-Path $root 'app\Povestitor.exe')"
