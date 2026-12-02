# Compile the KeepAwake tray app with the in-box .NET Framework 4.8 C# compiler.
# No .NET SDK, no NuGet packages, no network: only csc.exe and the framework assemblies.
#
# Produces two binaries from the same sources:
#   publish\KeepAwake.exe     GUI/tray application (winexe, embedded icon)
#   publish\KeepAwakeCli.exe  console companion (exe) for --status/--on/--off/--exit
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 [-Clean] [-Sign]
#   -Sign also signs both binaries with the local self-signed certificate
#   (see tools\sign.ps1; close any running KeepAwake.exe first).
# ASCII only: Windows PowerShell reads a .ps1 without a BOM as ANSI.
[CmdletBinding()]
param(
  [switch]$Clean,
  [switch]$Sign
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$outputDir = Join-Path $root 'publish'
$icon = Join-Path $root 'assets\app.ico'

$sources = @(
  (Join-Path $root 'src\KeepAwake.cs'),
  (Join-Path $root 'src\Diagnostics.cs'),
  (Join-Path $root 'src\TrayIcon.cs'),
  (Join-Path $root 'src\KeepAwakeApp.cs')
)

if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }
foreach ($source in $sources) {
  if (-not (Test-Path $source)) { throw "source not found: $source" }
}
if (-not (Test-Path $icon)) {
  Write-Output "icon missing; generating it ..."
  & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\make-icon.ps1')
  if (-not (Test-Path $icon)) { throw "icon generation failed: $icon" }
}

if ($Clean -and (Test-Path $outputDir)) { Remove-Item -Recurse -Force $outputDir }
if (-not (Test-Path $outputDir)) { New-Item -ItemType Directory -Path $outputDir | Out-Null }

$references = @(
  "/reference:`"$framework\System.dll`"",
  "/reference:`"$framework\System.Core.dll`"",
  "/reference:`"$framework\System.Drawing.dll`"",
  "/reference:`"$framework\System.Windows.Forms.dll`"",
  "/reference:`"$framework\Microsoft.CSharp.dll`""
)
$quotedSources = $sources | ForEach-Object { "`"$_`"" }
$shared = @('/nologo', '/codepage:65001', '/optimize+', '/warn:4', "/win32icon:`"$icon`"") + $references

function Build-Target {
  param([string]$Target, [string]$OutputName, [string[]]$Extra)
  $output = Join-Path $outputDir $OutputName
  $arguments = $shared + @("/target:$Target", "/out:`"$output`"") + $Extra + $quotedSources
  Write-Output "compiling $OutputName ..."
  & $csc @arguments
  if ($LASTEXITCODE -ne 0) { throw "compile failed: $OutputName (csc exit $LASTEXITCODE)" }
}

Build-Target -Target 'winexe' -OutputName 'KeepAwake.exe' -Extra @()
Build-Target -Target 'exe' -OutputName 'KeepAwakeCli.exe' -Extra @('/define:CONSOLE_CLI')

Get-ChildItem $outputDir -Filter '*.exe' | Sort-Object Name | ForEach-Object {
  Write-Output ("built: " + $_.Name + " (" + [Math]::Round($_.Length / 1024, 1) + " KB)")
}

if ($Sign) {
  Write-Output 'signing ...'
  & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\sign.ps1')
  if ($LASTEXITCODE -ne 0) { throw "sign failed (exit $LASTEXITCODE)" }
}
