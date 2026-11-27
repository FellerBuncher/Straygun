# Builds dist\Straygun-Setup.exe (with Straygun.exe inside). Needs uv: https://docs.astral.sh/uv/
#   .\build.ps1                     output in .\dist, temporary files in .\build
#   .\build.ps1 -OutDir D:\tmp\sg   put both somewhere else (e.g. when this drive is short on space)
param([string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$base = if ($OutDir) { $OutDir } else { $root }
$dist = Join-Path $base 'dist'
$work = Join-Path $base 'build'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $dist, $work | Out-Null

# 1. the tray app
uv run --no-project --with pyinstaller --with hidapi --with pystray --with pillow `
    pyinstaller --noconfirm --onefile --noconsole --name Straygun `
    --icon "$root\src\straygun.ico" --hidden-import pystray._win32 `
    --distpath "$work\app-dist" --workpath "$work\app" --specpath $work "$root\src\straygun.py"
if ($LASTEXITCODE) { throw "app build failed" }

# 2. the installer, with the app and the DCS export script bundled in
$payload = Join-Path $work 'files'
New-Item -ItemType Directory -Force $payload | Out-Null
Copy-Item "$work\app-dist\Straygun.exe", "$root\dcs\DCS-straygun.lua", "$root\src\settings.xml" $payload
uv run --no-project --with pyinstaller `
    pyinstaller --noconfirm --onefile --noconsole --name Straygun-Setup `
    --icon "$root\src\straygun.ico" `
    --add-data "$root\installer\Setup.ps1;." --add-data "$root\src\straygun.ico;." --add-data "$payload;files" `
    --distpath $dist --workpath "$work\setup" --specpath $work "$root\installer\setup_gui.py"
if ($LASTEXITCODE) { throw "setup build failed" }

Get-Item "$dist\Straygun-Setup.exe" | Select-Object FullName, Length
