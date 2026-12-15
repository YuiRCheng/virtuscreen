# Builds dist\VirtualScreenToggle.exe with the C# compiler that ships with .NET Framework.
# All runtime assets (icons, tray icon, bundled VDD driver + nefcon installer) are packed into
# a single embedded zip resource named "assets.zip" and extracted on first run.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\build.ps1

$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw     = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc    = Join-Path $fw 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe not found: $csc" }

$assets = Join-Path $root 'assets'
$src    = Join-Path $root 'src'
$outDir = Join-Path $root 'dist'
if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

$zip = Join-Path $outDir 'assets.zip'
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($assets, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$out = Join-Path $outDir 'VirtualScreenToggle.exe'
$cscArgs = @(
    '-nologo', '-target:winexe', '-optimize+',
    "-out:$out",
    "-win32icon:$(Join-Path $assets 'screenoff.ico')",
    "-resource:$zip,assets.zip",
    '-r:System.dll',
    '-r:System.Core.dll',
    '-r:System.Windows.Forms.dll',
    '-r:System.Drawing.dll',
    '-r:System.IO.Compression.dll',
    '-r:System.IO.Compression.FileSystem.dll',
    (Join-Path $src 'VirtualScreenToggle.cs')
)

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Host "Built: $out"
