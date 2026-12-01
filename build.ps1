# Rebuilds Taletape from src\Taletape into the app folder.
# The app's Data folder (library, positions, bookmarks, covers) is left untouched.
# Close Taletape before running this.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

if (Get-Process Taletape, Povestitor -ErrorAction SilentlyContinue) {
    throw 'Taletape is running. Close it first, then run this script again.'
}

dotnet publish (Join-Path $root 'src\Taletape\Taletape.csproj') `
    -c Release -r win-x64 --self-contained true -p:DebugType=none `
    -o (Join-Path $root 'app') --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
# The program from before the rename (Povestitor.exe and its files); the Data folder stays.
Remove-Item (Join-Path $root 'app\Povestitor.*') -ErrorAction SilentlyContinue

"Built $(Join-Path $root 'app\Taletape.exe')"
