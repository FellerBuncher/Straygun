<#
  Straygun installer / uninstaller.
    Install.bat    -> Setup.ps1            (install or reinstall/repair; safe to run any time)
    Uninstall.bat  -> Setup.ps1 -Uninstall
  Options: -Autostart / -NoAutostart  (skip the question), -Quiet (no prompts, autostart on)
  Migrates automatically from Raygun-Open (the previous name) and from Bamseco Raygun 2.x.
#>
param(
    [switch]$Uninstall,
    [switch]$Autostart,
    [switch]$NoAutostart,
    [switch]$Quiet,
    [string]$SavedGamesRoot   # testing: use this folder instead of the real Saved Games
)
$ErrorActionPreference = 'Stop'

$AppName    = 'Straygun'
$AppVersion = '3.4'
$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\$AppName"
$LuaName    = 'DCS-straygun.lua'
$ExportLine = "local dcsSg=require('lfs');dofile(dcsSg.writedir()..[[Scripts\$LuaName]])"
$ExportNote = '-- Straygun (A-10C UFC master caution light)'
$UninstKey  = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$AppName"
$StartupDir = [Environment]::GetFolderPath('Startup')
$ProgramsDir= [Environment]::GetFolderPath('Programs')
$StartupLnk = Join-Path $StartupDir "$AppName.lnk"
$MenuLnk    = Join-Path $ProgramsDir "$AppName.lnk"
$Src        = Join-Path $PSScriptRoot 'files'
$Stamp      = Get-Date -Format 'yyyyMMdd-HHmmss'
$Utf8NoBom  = New-Object System.Text.UTF8Encoding($false)

# previous name of this tool
$OldName       = 'Raygun-Open'
$OldInstallDir = Join-Path $env:LOCALAPPDATA "Programs\$OldName"
$OldUninstKey  = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$OldName"
$OldStartupLnk = Join-Path $StartupDir "$OldName.lnk"
$OldMenuLnk    = Join-Path $ProgramsDir "$OldName.lnk"

function Say($msg, $color = 'Gray') { Write-Host $msg -ForegroundColor $color }

function Get-DcsSavedGames {
    # Saved Games may be relocated; ask the shell for the real path.
    if ($SavedGamesRoot) { $sg = $SavedGamesRoot } else { $sg = $null }
    if (-not $SavedGamesRoot) { try {
        $sg = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders' -ErrorAction Stop).'{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}'
        if ($sg) { $sg = [Environment]::ExpandEnvironmentVariables($sg) }
    } catch {} }
    if (-not $sg -or -not (Test-Path $sg)) { $sg = Join-Path $env:USERPROFILE 'Saved Games' }
    $dirs = @(Get-ChildItem $sg -Directory -ErrorAction SilentlyContinue |
              Where-Object { $_.Name -match '^DCS(\..+)?$' } | ForEach-Object FullName)
    if (-not $dirs) { $dirs = @(Join-Path $sg 'DCS') }   # DCS never run yet: create the default one
    return $dirs
}

function Stop-App {
    # Straygun itself, plus Raygun-Open / Raygun 2.5 (all named Raygun.exe) which would hold the UDP port
    $p = Get-Process -Name 'Straygun', 'Raygun' -ErrorAction SilentlyContinue
    if ($p) { Say "  stopping running Straygun/Raygun..."; $p | Stop-Process -Force; Start-Sleep -Milliseconds 800 }
}

$script:Eol = "`r`n"
function Read-Lines($path) {
    if (-not (Test-Path $path)) { $script:Eol = "`r`n"; return @() }
    $raw = [IO.File]::ReadAllText($path)
    # keep the file's own line-ending style
    if ($raw.Contains("`r`n") -or -not $raw.Contains("`n")) { $script:Eol = "`r`n" } else { $script:Eol = "`n" }
    return @([IO.File]::ReadAllLines($path))
}
function Write-Lines($path, $lines) {
    [IO.File]::WriteAllText($path, (($lines -join $script:Eol) + $script:Eol), $Utf8NoBom)
}
function Test-Active($line, $pattern) { return ($line -match $pattern) -and ($line -notmatch '^\s*--') }

function Remove-OldRaygunOpen {
    # returns $true if the old install had autostart enabled
    $hadAutostart = Test-Path $OldStartupLnk
    $found = (Test-Path $OldInstallDir) -or (Test-Path $OldUninstKey) -or $hadAutostart -or (Test-Path $OldMenuLnk)
    if ($found) {
        Say "Removing previous install ($OldName)" 'Cyan'
        Remove-Item $OldStartupLnk, $OldMenuLnk -Force -ErrorAction SilentlyContinue
        Remove-Item $OldUninstKey -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item $OldInstallDir -Recurse -Force -ErrorAction SilentlyContinue
        Say "  removed $OldInstallDir and its shortcuts" 'Green'
    }
    return $hadAutostart
}

function Install-DcsHook($dcsDir) {
    $scripts = Join-Path $dcsDir 'Scripts'
    New-Item -ItemType Directory -Force $scripts | Out-Null

    # 1. export script
    Copy-Item (Join-Path $Src $LuaName) (Join-Path $scripts $LuaName) -Force
    Say "  $LuaName -> $scripts" 'Green'

    # 2. Export.lua hook line (replace an old Raygun line in place, else add ours)
    $export = Join-Path $scripts 'Export.lua'
    $lines = @(Read-Lines $export)
    $hasNew = @($lines | Where-Object { Test-Active $_ 'DCS-straygun\.lua' }).Count -gt 0
    $hasOld = @($lines | Where-Object { Test-Active $_ 'DCS-raygun\.lua' }).Count -gt 0
    if ($hasNew -and -not $hasOld) {
        Say "  Export.lua already loads $LuaName"
    } else {
        if (Test-Path $export) { Copy-Item $export "$export.$Stamp.bak" }
        $new = New-Object System.Collections.Generic.List[string]
        $placed = $hasNew
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $l = $lines[$i]
            if (Test-Active $l 'DCS-raygun\.lua') {
                if (-not $placed) {
                    # swap the comment just above it too, if it is the old Raygun label
                    if ($new.Count -gt 0 -and $new[$new.Count - 1] -match '^-- Raygun(-Open)?( \(|\s*$)') { $new[$new.Count - 1] = $ExportNote }
                    else { $new.Add($ExportNote) }
                    $new.Add($ExportLine); $placed = $true
                } elseif ($new.Count -gt 0 -and $new[$new.Count - 1] -match '^-- Raygun(-Open)?( \(|\s*$)') {
                    $new.RemoveAt($new.Count - 1)
                }
                continue
            }
            $new.Add($l)
        }
        if (-not $placed) {
            # Some tools (e.g. DCSNavLink) want their closing block to stay last: insert before it.
            $idx = -1
            for ($i = 0; $i -lt $new.Count; $i++) { if ($new[$i] -match 'DCSNavLink\.lua \(end\)') { $idx = $i; break } }
            $block = [string[]]@($ExportNote, $ExportLine)
            if ($idx -ge 0) { $new.InsertRange($idx, $block) } else { $new.AddRange($block) }
        }
        Write-Lines $export $new
        if ($hasOld) { Say "  replaced the old Raygun line in Export.lua (backup: Export.lua.$Stamp.bak)" 'Green' }
        else { Say "  added Straygun line to Export.lua (backup: Export.lua.$Stamp.bak)" 'Green' }
    }

    # 3. old export script: drop our own previous version, keep Bamseco's original as a backup
    $oldLua = Join-Path $scripts 'DCS-raygun.lua'
    if (Test-Path $oldLua) {
        if (Select-String -Path $oldLua -Pattern 'Raygun-Open' -Quiet) { Remove-Item $oldLua -Force; Say "  removed old Raygun-Open DCS-raygun.lua" }
        else { Move-Item $oldLua "$oldLua.$Stamp.bak" -Force; Say "  old Bamseco DCS-raygun.lua kept as DCS-raygun.lua.$Stamp.bak" }
    }

    # 4. retire the old Raygun 2.5 exe if it lives in Scripts (it would grab the same UDP port)
    $oldExe = Join-Path $scripts 'Raygun.exe'
    if (Test-Path $oldExe) {
        Rename-Item $oldExe "Raygun-2.5.exe.disabled" -Force -ErrorAction SilentlyContinue
        Say "  old Raygun 2.5 exe renamed to Raygun-2.5.exe.disabled"
    }
}

function Uninstall-DcsHook($dcsDir) {
    $scripts = Join-Path $dcsDir 'Scripts'
    $export = Join-Path $scripts 'Export.lua'
    $lines = @(Read-Lines $export)
    if ($lines | Where-Object { $_ -match 'DCS-straygun\.lua' }) {
        Copy-Item $export "$export.$Stamp.bak"
        $kept = $lines | Where-Object { $_ -notmatch 'DCS-straygun\.lua' -and $_ -notmatch '^-- Straygun( \(|\s*$)' }
        Write-Lines $export @($kept)
        Say "  removed Straygun line from $export" 'Green'
    }
    $lua = Join-Path $scripts $LuaName
    if (Test-Path $lua) { Remove-Item $lua -Force; Say "  removed $lua" 'Green' }
}

function New-Shortcut($path, $target, $arguments = "") {
    $ws = New-Object -ComObject WScript.Shell
    $s = $ws.CreateShortcut($path)
    $s.TargetPath = $target
    $s.Arguments = $arguments
    $s.WorkingDirectory = Split-Path $target
    $s.IconLocation = "$target,0"
    $s.Description = 'Straygun: DCS master caution light for the A-10C UFC'
    $s.Save()
}

# ---------------------------------------------------------------------------------------------
if ($Uninstall) {
    Say "Uninstalling $AppName" 'Cyan'
    Stop-App
    foreach ($d in Get-DcsSavedGames) { Say $d; Uninstall-DcsHook $d }
    Remove-Item $StartupLnk, $MenuLnk -Force -ErrorAction SilentlyContinue
    Remove-Item $UninstKey -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $InstallDir) {
        # we may be running from inside $InstallDir: delete it after this process exits
        Start-Process -WindowStyle Hidden cmd.exe "/c timeout /t 3 >nul & rmdir /s /q `"$InstallDir`""
    }
    Say "Done. $AppName removed." 'Green'
    return
}

Say "Installing $AppName $AppVersion" 'Cyan'
foreach ($f in 'Straygun.exe', $LuaName, 'settings.xml') {
    if (-not (Test-Path (Join-Path $Src $f))) { throw "Missing files\$f next to Setup.ps1 - extract the whole zip first." }
}
Stop-App

# carry settings over from the previous name before removing it
$settings = Join-Path $InstallDir 'settings.xml'
New-Item -ItemType Directory -Force $InstallDir | Out-Null
$oldSettings = Join-Path $OldInstallDir 'settings.xml'
if (-not (Test-Path $settings) -and (Test-Path $oldSettings)) { Copy-Item $oldSettings $settings; Say "  settings.xml carried over from $OldName" }
$oldAutostart = Remove-OldRaygunOpen

# program files
Copy-Item (Join-Path $Src 'Straygun.exe') $InstallDir -Force
if (Test-Path $settings) { Say "  keeping existing settings.xml" } else { Copy-Item (Join-Path $Src 'settings.xml') $InstallDir }
Copy-Item (Join-Path $Src $LuaName) $InstallDir -Force          # reference copy
Copy-Item $PSCommandPath (Join-Path $InstallDir 'Setup.ps1') -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force (Join-Path $InstallDir 'files') | Out-Null
Copy-Item (Join-Path $Src '*') (Join-Path $InstallDir 'files') -Force -ErrorAction SilentlyContinue
@"
@echo off
cd /d "%TEMP%"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup.ps1" -Uninstall
pause
"@ | Set-Content -Path (Join-Path $InstallDir 'Uninstall.bat') -Encoding ASCII
$exe = Join-Path $InstallDir 'Straygun.exe'
Say "  program -> $InstallDir" 'Green'

# DCS side
foreach ($d in Get-DcsSavedGames) { Say $d; Install-DcsHook $d }

# shortcuts
New-Shortcut $MenuLnk $exe
if (-not $Autostart -and -not $NoAutostart) {
    if ($Quiet -or $oldAutostart -or (Test-Path $StartupLnk)) { $Autostart = $true }
    else {
        $ans = Read-Host "Start Straygun automatically when Windows starts? [Y/n]"
        $Autostart = ($ans -eq '' -or $ans -match '^[yYjJ]')
    }
}
if ($Autostart) { New-Shortcut $StartupLnk $exe; Say "  autostart enabled" 'Green' }
else { Remove-Item $StartupLnk -Force -ErrorAction SilentlyContinue; Say "  autostart disabled" }

# Apps & features entry
New-Item -Path $UninstKey -Force | Out-Null
$props = @{
    DisplayName = $AppName; DisplayVersion = $AppVersion; Publisher = 'Straygun (community)'
    DisplayIcon = $exe; InstallLocation = $InstallDir; NoModify = 1; NoRepair = 1
    UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\Setup.ps1`" -Uninstall"
}
foreach ($k in $props.Keys) { New-ItemProperty -Path $UninstKey -Name $k -Value $props[$k] -Force | Out-Null }

Start-Process $exe -WorkingDirectory $InstallDir
Say ""
Say "Done. Straygun is running in the system tray (amber light icon)." 'Green'
Say "Right-click the tray icon -> 'Test (blink)' to check the UFC light."
