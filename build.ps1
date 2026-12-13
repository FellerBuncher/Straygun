# Builds dist\Straygun-Setup.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# The one exe is both the installer and the tray app: installed as Straygun.exe it runs the app.
#   .\build.ps1                     output in .\dist, temporary files in .\obj
#   .\build.ps1 -OutDir D:\tmp\sg   put both somewhere else
param([string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$base = if ($OutDir) { $OutDir } else { $root }
$dist = Join-Path $base 'dist'
$obj  = Join-Path $base 'obj'
New-Item -ItemType Directory -Force $dist, $obj | Out-Null

$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }

$exe = Join-Path $dist 'Straygun-Setup.exe'
$src = Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /debug- `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:System.Web.Extensions.dll `
    "/win32icon:$root\src\straygun.ico" "/win32manifest:$root\src\app.manifest" `
    "/resource:$root\dcs\DCS-straygun.lua,DCS-straygun.lua" "/resource:$root\src\settings.xml,settings.xml" `
    "/out:$exe" @src
if ($LASTEXITCODE) { throw "compile failed" }

Get-Item $exe | Select-Object FullName, Length
