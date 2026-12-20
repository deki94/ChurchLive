# Generates lib\Interop.BMDSwitcherAPI.dll (the .NET wrapper for the ATEM Switchers SDK COM API).
# Requirements:
#   - ATEM Software Control installed (it installs and registers BMDSwitcherAPI64.dll)
#   - Windows PowerShell 5.1 (64-bit, built into Windows). TlbImp.exe from the Windows SDK is used when present,
#     otherwise the type library is converted with .NET Framework's TypeLibConverter (no Visual Studio needed).
# Usage (from the repository root):
#   powershell -ExecutionPolicy Bypass -File tools\gen-atem-interop.ps1 [-ApiDll <path to BMDSwitcherAPI64.dll>]

# -ApiDll also accepts a type library (.tlb), as produced by MIDL from lib\atem-sdk\BMDSwitcherAPI.idl in CI.
# -Out writes the wrapper somewhere else (ChurchLive itself uses this to regenerate it on the operator's PC).
param([string]$ApiDll = "", [string]$Out = "")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dest = if ($Out) { [IO.Path]::GetFullPath($Out) } else { Join-Path $root "lib\Interop.BMDSwitcherAPI.dll" }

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

New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
Write-Host "Using $ApiDll"

if ($tlbimp) {
    & $tlbimp $ApiDll /out:$dest /namespace:BMDSwitcherAPI /machine:X64 /nologo
    if ($LASTEXITCODE -ne 0) { throw "TlbImp failed with exit code $LASTEXITCODE" }
    Write-Host "Generated $dest (TlbImp)"
    return
}

# No Windows SDK: do the same conversion TlbImp does, through .NET Framework.
if ($PSVersionTable.PSEdition -ne "Desktop") {
    throw "Run this script with Windows PowerShell (powershell.exe), not PowerShell 7 (pwsh)."
}
if (-not [Environment]::Is64BitProcess) {
    throw "Run this script in 64-bit Windows PowerShell."
}

Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

public static class AtemTypeLibConverter
{
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void LoadTypeLibEx(string file, int regKind, [MarshalAs(UnmanagedType.Interface)] out object typeLib);

    private sealed class Sink : ITypeLibImporterNotifySink
    {
        public void ReportEvent(ImporterEventKind kind, int code, string message) { Console.WriteLine(message); }
        public Assembly ResolveRef(object typeLib) { return null; }
    }

    public static void Convert(string apiDll, string outPath)
    {
        object typeLib;
        LoadTypeLibEx(apiDll, 2 /* REGKIND_NONE */, out typeLib);
        var converter = new TypeLibConverter();
        var builder = converter.ConvertTypeLibToAssembly(typeLib, outPath,
            TypeLibImporterFlags.ImportAsX64, new Sink(), null, null, "BMDSwitcherAPI", null);
        builder.Save(Path.GetFileName(outPath));
    }
}
"@

if (Test-Path $dest) { Remove-Item $dest -Force }
[AtemTypeLibConverter]::Convert($ApiDll, $dest)
if (-not (Test-Path $dest)) { throw "Conversion did not produce $dest" }
Write-Host "Generated $dest (TypeLibConverter)"
