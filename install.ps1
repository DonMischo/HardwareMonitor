<#
.SYNOPSIS
  Builds Hardware monitor and puts it into Program Files, where it may start with Windows.
.PARAMETER StartWithWindows
  Also starts it at every login, in the tray and with admin rights.
.PARAMETER Uninstall
  Removes the app, its Start menu entry and the start with Windows. Your settings stay.
#>
param([switch]$StartWithWindows, [switch]$Uninstall, [string]$BuiltFiles, [switch]$Elevated)
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:ProgramFiles 'HardwareMonitor'
$exe = Join-Path $target 'HardwareMonitor.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Hardware monitor.lnk'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

# Never ask a second time, or a failed check would start one copy after another.
if ($Elevated -and -not $isAdmin) { exit 5 }

if (-not $isAdmin) {
    # Build without admin rights. Only the copying needs them.
    if (-not $Uninstall) {
        $BuiltFiles = Join-Path $PSScriptRoot 'src\App\bin\publish'
        if (Test-Path $BuiltFiles) { Remove-Item $BuiltFiles -Recurse -Force }
        & dotnet publish (Join-Path $PSScriptRoot 'src\App\App.csproj') -c Release -r win-x64 --self-contained false -o $BuiltFiles --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
    }
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
    if ($Uninstall) { $arguments += '-Uninstall' } else { $arguments += '-BuiltFiles', "`"$BuiltFiles`"" }
    if ($StartWithWindows) { $arguments += '-StartWithWindows' }
    $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList $arguments
    if ($p.ExitCode -eq 2) { throw 'Hardware monitor is running. End it with "Exit" in the menu of its tray icon, then try again.' }
    if ($p.ExitCode -ne 0) { throw "This did not work (code $($p.ExitCode)). Nothing is installed completely." }
    if ($Uninstall) { 'Hardware monitor is removed. Your settings are still in %APPDATA%\HardwareMonitor.' }
    else { "Hardware monitor is installed in $target. You find it in the Start menu." }
    return
}

try {
    if (Get-Process HardwareMonitor -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) { exit 2 }

    if ($Uninstall) {
        if (Test-Path $exe) { Start-Process $exe -ArgumentList '--autostart', 'off' -Wait }
        if (Test-Path $shortcut) { Remove-Item $shortcut -Force }
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        exit 0
    }

    if (-not (Test-Path (Join-Path $BuiltFiles 'HardwareMonitor.exe'))) { exit 3 }
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    # A new folder takes over the permissions of Program Files, which the start with Windows relies on.
    New-Item -ItemType Directory $target | Out-Null
    Copy-Item (Join-Path $BuiltFiles '*') $target -Recurse

    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    $link.TargetPath = $exe
    $link.Save()

    if ($StartWithWindows) {
        $p = Start-Process $exe -ArgumentList '--autostart', 'on' -Wait -PassThru
        if ($p.ExitCode -ne 0) { exit 4 }
    }
    exit 0
}
catch { exit 1 }
