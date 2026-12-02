# Install KeepAwake to %LOCALAPPDATA%\KeepAwake and launch it from there.
#
# Why: files built inside the DSH workspace inherit a Low mandatory integrity label
# from that directory. Windows starts a process from a Low-labeled image at Low
# integrity, and Low-integrity processes cannot register tray icons (UIPI denies
# Shell_NotifyIcon with ACCESS_DENIED). Copying the binaries to a normal folder
# drops that inherited label.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\install.ps1 [-NoShortcut]
# ASCII only: Windows PowerShell reads a .ps1 without a BOM as ANSI.
[CmdletBinding()]
param(
  [switch]$NoShortcut
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$source = Join-Path $root 'publish'
$dest = Join-Path $env:LOCALAPPDATA 'KeepAwake'

$running = Get-Process KeepAwake, KeepAwakeCli -ErrorAction SilentlyContinue
if ($running -ne $null) {
  Write-Output "KeepAwake is running; close it first (tray menu -> Exit)."
  exit 3
}

if (-not (Test-Path $dest)) { New-Item -ItemType Directory -Path $dest | Out-Null }

foreach ($name in @('KeepAwake.exe', 'KeepAwakeCli.exe')) {
  $from = Join-Path $source $name
  if (-not (Test-Path $from)) { throw "missing build output: $from" }
  Copy-Item -Path $from -Destination (Join-Path $dest $name) -Force
}

Write-Output ("installed to " + $dest)
foreach ($name in @('KeepAwake.exe', 'KeepAwakeCli.exe')) {
  $path = Join-Path $dest $name
  $label = (& icacls.exe $path 2>&1 | Select-String 'Mandatory Label' | Select-Object -First 1)
  $text = if ($label -eq $null) { 'no integrity label (launches at the caller level)' } else { $label.Line.Trim() }
  Write-Output ("  " + $name + ": " + $text)
}

if (-not $NoShortcut) {
  try {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $linkPath = Join-Path $desktop 'KeepAwake.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($linkPath)
    $link.TargetPath = Join-Path $dest 'KeepAwake.exe'
    $link.WorkingDirectory = $dest
    $link.Description = 'Keep awake'
    $link.Save()
    Write-Output ("desktop shortcut: " + $linkPath)
  } catch {
    Write-Output ("desktop shortcut failed: " + $_.Exception.Message)
  }
}

Write-Output ''
Write-Output 'start it from the installed copy:'
Write-Output ('  ' + (Join-Path $dest 'KeepAwake.exe'))
