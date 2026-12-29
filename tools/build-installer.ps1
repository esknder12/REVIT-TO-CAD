<#
.SYNOPSIS
  Builds the SheetMerge installer EXE in one command:
    dist\installer\SheetMerge-Setup-1.0.14.exe

.DESCRIPTION
  Steps (fully automatic):
    1. Builds the Revit add-ins + AutoCAD merge plug-ins for every Revit /
       AutoCAD version installed on this PC (via tools\build.ps1, staged
       under dist\Revit<Year>\SheetMerge\).
    2. Finds Inno Setup's ISCC.exe. If Inno Setup is missing, tries to install
       it with winget (JRSoftware.InnoSetup). If that is not possible, prints
       the download link and stops — re-run this script afterwards.
    3. Compiles installer\SheetMerge.iss into the setup EXE and opens the
       output folder.

  Prerequisites on THIS PC: Revit 2023-2027 and/or AutoCAD 2023+ installed,
  Visual Studio 2022 with Desktop development with .NET (or the .NET SDKs),
  and an internet connection only if Inno Setup needs downloading.

.PARAMETER Configuration
  Debug or Release (default Release).

.PARAMETER SkipBuild
  Skip rebuilding the add-ins; only compile the installer from the existing
  dist\Revit<Year> staging folders.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1

.EXAMPLE
  # Fastest: skip the EXE entirely and install straight onto this PC:
  powershell -ExecutionPolicy Bypass -File tools\build.ps1 -Install
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir = Join-Path $RepoRoot "dist"
$InstallerScript = Join-Path $RepoRoot "installer\SheetMerge.iss"
$OutputDir = Join-Path $DistDir "installer"
$ExeName = "SheetMerge-Setup-1.0.14.exe"
$ExePath = Join-Path $OutputDir $ExeName

function Find-Iscc {
    $candidates = @(
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) { return $candidate }
    }
    $fromPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($fromPath) { return $fromPath.Source }
    return $null
}

Write-Host "=== SheetMerge EXE builder ===" -ForegroundColor Cyan

# --- 1. Build + stage the add-ins --------------------------------------------
if (-not $SkipBuild) {
    Write-Host "`n[1/3] Building add-ins for the Revit/AutoCAD versions on this PC..."
    $buildScript = Join-Path $PSScriptRoot "build.ps1"
    & $buildScript -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "The add-in build failed. Fix the errors above, then re-run this script."
    }
}
else {
    Write-Host "`n[1/3] Skipping build (using existing dist\ staging)..."
}

$staged = Get-ChildItem $DistDir -Directory -ErrorAction SilentlyContinue |
    Where-Object { Test-Path (Join-Path $_.FullName "SheetMerge") }
if (-not $staged) {
    throw "No staged add-in payloads were found under dist\. Run without -SkipBuild so the add-ins are built first (Revit must be installed on this PC)."
}
Write-Host "    Staged editions: $(($staged | ForEach-Object { $_.Name }) -join ', ')"

# --- 2. Find (or fetch) Inno Setup -------------------------------------------
Write-Host "`n[2/3] Looking for Inno Setup (ISCC.exe)..."
$iscc = Find-Iscc
if (-not $iscc) {
    Write-Host "    Inno Setup not found. Trying winget install JRSoftware.InnoSetup ..."
    $winget = Get-Command winget -ErrorAction SilentlyContinue
    if ($winget) {
        try {
            & winget install --id JRSoftware.InnoSetup -e --silent --accept-package-agreements --accept-source-agreements | Out-Null
        }
        catch {
            Write-Host "    winget install did not complete: $($_.Exception.Message)"
        }
    }
    $iscc = Find-Iscc
}
if (-not $iscc) {
    Write-Host ""
    Write-Host "Inno Setup is needed to compile the EXE. Install it (free, 1 minute), then re-run this script:" -ForegroundColor Yellow
    Write-Host "    winget install JRSoftware.InnoSetup"
    Write-Host "    or download from https://jrsoftware.org/isdl.php"
    Write-Host ""
    Write-Host "Your add-ins ARE built and staged under dist\ - once Inno Setup is installed, this command finishes the EXE:"
    Write-Host "    powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1 -SkipBuild"
    throw "ISCC.exe (Inno Setup) not found; EXE not built yet."
}
Write-Host "    Found: $iscc"

# --- 3. Compile the installer EXE ---------------------------------------------
# Inno requires every [Files] Source folder in SheetMerge.iss to exist at
# compile time, even for Revit editions not built on this machine.
foreach ($year in 2023, 2024, 2025, 2026, 2027) {
    $dir = Join-Path $DistDir "Revit$year\SheetMerge"
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    if (-not (Get-ChildItem $dir -File -ErrorAction SilentlyContinue)) {
        Set-Content -Path (Join-Path $dir "placeholder.txt") -Value "No SheetMerge edition was built for Revit $year on this machine." -Encoding utf8
    }
}
Write-Host "`n[3/3] Compiling $ExeName ..."
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
if (Test-Path $ExePath) { Remove-Item $ExePath -Force }

$compileOutput = & $iscc "/Q" $InstallerScript 2>&1
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $ExePath)) {
    Write-Host ($compileOutput | Out-String)
    throw "Inno Setup compilation failed (exit code $LASTEXITCODE). See output above."
}

$sizeMb = [math]::Round((Get-Item $ExePath).Length / 1MB, 2)
Write-Host ""
Write-Host "=== DONE ===" -ForegroundColor Green
Write-Host "Installer EXE : $ExePath"
Write-Host "Size          : $sizeMb MB"
Write-Host "Send this single file to users. Double-clicking it installs SheetMerge"
Write-Host "for every Revit version detected on their PC (restart Revit afterwards)."
Write-Host ""

Start-Process explorer.exe -ArgumentList ("`"" + $OutputDir + "`"")
