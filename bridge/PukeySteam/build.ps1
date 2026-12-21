<#
.SYNOPSIS
    Builds bridge/PukeySteam/pukey_steam.dll (x64) using MSVC (cl.exe).
.DESCRIPTION
    Compiles pukey_steam.cpp into a self-contained x64 DLL with zero external SDK dependencies.
    The resulting .dll is ignored by .gitignore (only sources and build.ps1 live in Git).
.PARAMETER CopyToGame
    Optional switch to copy the built pukey_steam.dll directly into the detected game's
    ue4ss\Mods\PukeyBridge\Scripts\ folder for live testing.
.PARAMETER GameDir
    Optional explicit game directory when using -CopyToGame.
#>
param(
    [switch]$CopyToGame,
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\PUKEY_GODDESS_SHOT_TRICK"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcFile = Join-Path $scriptDir "pukey_steam.cpp"
$outDll = Join-Path $scriptDir "pukey_steam.dll"
$objDir = Join-Path $scriptDir "obj"

if (-not (Test-Path $srcFile)) {
    throw "Source file not found: $srcFile"
}

$vcvarsCandidates = @(
    "C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat",
    "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat",
    "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat",
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat",
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat"
)

$vcvars = $vcvarsCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $vcvars) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($vsPath) {
            $candidate = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
            if (Test-Path $candidate) {
                $vcvars = $candidate
            }
        }
    }
}
if (-not $vcvars) {
    throw "vcvars64.bat not found. Install Visual Studio C++ x64 build tools (MSVC)."
}

New-Item -ItemType Directory -Force -Path $objDir | Out-Null

Write-Host "Using MSVC environment: $vcvars"
Write-Host "Building $outDll (x64)..."

$cmd = "`"$vcvars`" >nul && cl.exe /nologo /std:c++17 /LD /O2 /EHsc /W4 /WX /DWIN32_LEAN_AND_MEAN /DNOMINMAX /Fo`"$objDir\\`" /Fe:`"$outDll`" `"$srcFile`" ws2_32.lib /link /IMPLIB:`"$objDir\pukey_steam.lib`""
& cmd.exe /c $cmd
if ($LASTEXITCODE -ne 0) {
    throw "MSVC build failed with exit code $LASTEXITCODE"
}

if (-not (Test-Path $outDll)) {
    throw "Expected output DLL was not produced: $outDll"
}

$info = Get-Item $outDll
Write-Host "SUCCESS: Built $($info.FullName) ($($info.Length) bytes)"

if ($CopyToGame) {
    $destDir = Join-Path $GameDir "PUKEY_GODDESS_SHOT_TRICK\Binaries\Win64\ue4ss\Mods\PukeyBridge\Scripts"
    if (-not (Test-Path $destDir)) {
        New-Item -ItemType Directory -Force -Path $destDir | Out-Null
    }
    $destDll = Join-Path $destDir "pukey_steam.dll"
    Copy-Item -Path $outDll -Destination $destDll -Force
    Write-Host "Copied to game mod folder: $destDll"
}
