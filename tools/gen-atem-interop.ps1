# Generates lib\Interop.BMDSwitcherAPI.dll (the .NET wrapper for the ATEM Switchers SDK COM API).
# Requirements:
#   - ATEM Software Control installed (it installs and registers BMDSwitcherAPI64.dll)
#   - TlbImp.exe from the Windows SDK ".NET Framework 4.8 Tools" (installed with Visual Studio)
# Usage (from the repository root):
#   powershell -ExecutionPolicy Bypass -File tools\gen-atem-interop.ps1 [-ApiDll <path to BMDSwitcherAPI64.dll>]

param([string]$ApiDll = "")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "lib\Interop.BMDSwitcherAPI.dll"

if (-not $ApiDll) {
    $searchRoots = @("${env:ProgramFiles(x86)}\Blackmagic Design", "$env:ProgramFiles\Blackmagic Design") | Where-Object { Test-Path $_ }
    $ApiDll = Get-ChildItem -Path $searchRoots -Recurse -Filter "BMDSwitcherAPI64.dll" -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $ApiDll -or -not (Test-Path $ApiDll)) {
    throw "BMDSwitcherAPI64.dll not found. Install ATEM Software Control, or pass -ApiDll <path>."
}

$tlbimp = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows" -Recurse -Filter "TlbImp.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "x64" } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $tlbimp) {
    throw "TlbImp.exe not found. Install '.NET Framework 4.8 development tools' in the Visual Studio Installer."
}

New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null
Write-Host "Using $ApiDll"
& $tlbimp $ApiDll /out:$out /namespace:BMDSwitcherAPI /machine:X64 /nologo
if ($LASTEXITCODE -ne 0) { throw "TlbImp failed with exit code $LASTEXITCODE" }
Write-Host "Generated $out"
