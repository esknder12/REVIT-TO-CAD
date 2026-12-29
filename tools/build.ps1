<#
.SYNOPSIS
  Builds SheetMerge for the Revit (and AutoCAD) versions installed on this PC,
  stages the results under dist\, and optionally installs them.

.DESCRIPTION
  One shared code base compiles into:
    * SheetMerge.Revit2023 / 2024  (.NET Framework 4.8 add-ins)
    * SheetMerge.Revit2025 / 2026  (.NET 8 add-ins)
    * SheetMerge.Revit2027         (.NET 10 add-in)
    * SheetMerge.AutoCAD (net48 for AutoCAD 2023-2024, net8 for 2025-2026)
  Only versions whose Revit/AutoCAD installs are found are built; everything
  else is reported as skipped with the reason.

  Prerequisites (Windows): Visual Studio 2022 (Desktop development with .NET),
  the .NET 8 SDK for Revit/AutoCAD 2025+, the .NET Framework 4.8 targeting pack
  for 2023-2024, and the .NET 10 SDK for Revit 2027.

.PARAMETER RevitVersions
  Explicit list such as 2023,2026. Default: auto-detect installed versions.

.PARAMETER Configuration
  Debug or Release (default Release).

.PARAMETER Install
  Also copy each built edition into %APPDATA%\SheetMerge\Revit<Year> and write
  its .addin manifest into %APPDATA%\Autodesk\Revit\Addins\<Year>\.
  Revit picks the add-in up on next start. No administrator rights needed.

.PARAMETER InstallRoot
  Override the per-user install root (default %APPDATA%\SheetMerge).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\build.ps1 -Install
#>
[CmdletBinding()]
param(
    [string[]]$RevitVersions = @(),
    [string]$Configuration = "Release",
    [switch]$Install,
    [string]$InstallRoot = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($InstallRoot)) {
    $InstallRoot = Join-Path $env:APPDATA "SheetMerge"
}

function Find-InstallDir([string]$Product, [int]$Year) {
    $candidates = @(
        (Join-Path $env:ProgramFiles "Autodesk\$Product $Year"),
        (Join-Path ${env:ProgramFiles(x86)} "Autodesk\$Product $Year")
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path (Join-Path $candidate "Revit.exe")) -or ($candidate -and (Test-Path (Join-Path $candidate "acad.exe")))) {
            return $candidate
        }
    }
    # Registry fallback (Autodesk install locations), read-only.
    foreach ($root in @("HKLM:\SOFTWARE\Autodesk\$Product", "HKLM:\SOFTWARE\WOW6432Node\Autodesk\$Product")) {
        if (Test-Path $root) {
            $hit = Get-ChildItem $root -Recurse -ErrorAction SilentlyContinue |
                Where-Object { $_.GetValue("Location") -and ($_.GetValue("Location") -match [string]$Year) } |
                Select-Object -First 1
            if ($hit) { return $hit.GetValue("Location") }
        }
    }
    return $null
}

function Invoke-DotnetBuild([string]$ProjectPath, [hashtable]$Properties, [string]$Label) {
    $args = @("build", $ProjectPath, "-c", $Configuration, "--nologo", "-v", "quiet")
    foreach ($key in $Properties.Keys) { $args += "-p:$key=$($Properties[$key])" }
    Write-Host "  Building $Label ..." -NoNewline
    $output = & dotnet @args 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Host " FAILED"
        Write-Host ($output | Select-Object -Last 25 | Out-String)
        return $false
    }
    Write-Host " OK"
    return $true
}

function Copy-IfExists([string]$Source, [string]$Destination) {
    if (Test-Path $Source) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Destination) | Out-Null
        Copy-Item $Source $Destination -Force
    }
}

# --- prerequisites -----------------------------------------------------------
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET SDK ('dotnet') was not found. Install Visual Studio 2022 with Desktop development with .NET (or the standalone .NET 8 SDK), then run this script again."
}

# --- detect versions ---------------------------------------------------------
$allYears = @(2023, 2024, 2025, 2026, 2027)
if ($RevitVersions.Count -eq 0) { $RevitVersions = $allYears }
$revitDirs = @{}
foreach ($year in $RevitVersions) {
    $dir = Find-InstallDir "Revit" ([int]$year)
    if ($dir) { $revitDirs[[int]$year] = $dir }
}
$acadDirs = @{}
foreach ($year in @(2023, 2024, 2025, 2026)) {
    $dir = Find-InstallDir "AutoCAD" $year
    if ($dir) { $acadDirs[$year] = $dir }
}

# --- build AutoCAD merge plug-ins (needed by every Revit edition) ------------
$acadNet48Dll = $null
$acadNet8Dll = $null
$acadNet48Core = $null
$acadNet8Core = $null

$acadOldDir = $null
foreach ($y in @(2024, 2023)) { if ($acadDirs.ContainsKey($y)) { $acadOldDir = $acadDirs[$y]; break } }
if ($acadOldDir) {
    $proj = Join-Path $RepoRoot "src\SheetMerge.AutoCAD2023\SheetMerge.AutoCAD2023.csproj"
    if (Invoke-DotnetBuild $proj @{ AutoCad2023Path = $acadOldDir } "AutoCAD merge plug-in (net48, from $acadOldDir)") {
        $acadNet48Dll = Join-Path $RepoRoot "src\SheetMerge.AutoCAD2023\bin\$Configuration\net48\SheetMerge.AutoCAD.dll"
        $acadNet48Core = Join-Path $RepoRoot "src\SheetMerge.AutoCAD2023\bin\$Configuration\net48\SheetMerge.Core.dll"
    }
}
$acadNewDir = $null
foreach ($y in @(2026, 2025)) { if ($acadDirs.ContainsKey($y)) { $acadNewDir = $acadDirs[$y]; break } }
if ($acadNewDir) {
    $proj = Join-Path $RepoRoot "src\SheetMerge.AutoCAD2025\SheetMerge.AutoCAD2025.csproj"
    if (Invoke-DotnetBuild $proj @{ AutoCad2025Path = $acadNewDir } "AutoCAD merge plug-in (net8, from $acadNewDir)") {
        $acadNet8Dll = Join-Path $RepoRoot "src\SheetMerge.AutoCAD2025\bin\$Configuration\net8.0-windows\SheetMerge.AutoCAD.dll"
        $acadNet8Core = Join-Path $RepoRoot "src\SheetMerge.AutoCAD2025\bin\$Configuration\net8.0-windows\SheetMerge.Core.dll"
    }
}
if (-not $acadOldDir -and -not $acadNewDir) {
    Write-Warning "No AutoCAD 2023+ install was found, so the merge plug-in was not built. The Revit add-in will still build and can export separate DWGs; merging needs AutoCAD plug-ins built from a machine with AutoCAD installed (or build on a machine that has it and copy the AutoCAD folder)."
}

# --- build + stage each Revit edition ---------------------------------------
$addinTemplate = Join-Path $RepoRoot "installer\SheetMerge.addin.template"
$templateText = Get-Content $addinTemplate -Raw
$summary = New-Object System.Collections.Generic.List[string]

foreach ($year in $allYears) {
    if ($RevitVersions -notcontains $year) { continue }
    if (-not $revitDirs.ContainsKey($year)) {
        $summary.Add("Revit $year : SKIPPED (not installed on this PC)")
        continue
    }
    $revitDir = $revitDirs[$year]
    $proj = Join-Path $RepoRoot "src\SheetMerge.Revit$year\SheetMerge.Revit$year.csproj"
    $props = @{}
    $props["Revit${year}Path"] = $revitDir
    Write-Host "Revit $year ($revitDir):"
    if (-not (Invoke-DotnetBuild $proj $props "SheetMerge.Revit$year")) {
        $summary.Add("Revit $year : FAILED (see output above)")
        continue
    }

    $tfmFolder = if ($year -le 2024) { "net48" } elseif ($year -le 2026) { "net8.0-windows" } else { "net10.0-windows" }
    $binDir = Join-Path $RepoRoot "src\SheetMerge.Revit$year\bin\$Configuration\$tfmFolder"
    $dllName = "SheetMerge.Revit$year.dll"
    if (-not (Test-Path (Join-Path $binDir $dllName))) {
        $summary.Add("Revit $year : FAILED (output dll not found)")
        continue
    }

    $stageRoot = Join-Path $RepoRoot "dist\Revit$year"
    $stagePayload = Join-Path $stageRoot "SheetMerge"
    New-Item -ItemType Directory -Force -Path $stagePayload | Out-Null
    # Copy the complete build output (add-in DLL + SheetMerge.Core + dependency DLLs
    # such as Microsoft.Win32.Registry.dll + .deps.json/.runtimeconfig.json). Copying
    # only the two SheetMerge DLLs can make Revit fail to load the add-in (.NET 8).
    foreach ($file in Get-ChildItem (Join-Path $binDir "*.dll"), (Join-Path $binDir "*.json") -ErrorAction SilentlyContinue) {
        Copy-Item $file.FullName (Join-Path $stagePayload $file.Name) -Force
    }
    if ($acadNet48Dll) {
        $acad48Dir = Split-Path $acadNet48Dll
        New-Item -ItemType Directory -Force -Path (Join-Path $stagePayload "AutoCAD\net48") | Out-Null
        foreach ($file in Get-ChildItem (Join-Path $acad48Dir "*.dll"), (Join-Path $acad48Dir "*.json") -ErrorAction SilentlyContinue) {
            Copy-Item $file.FullName (Join-Path $stagePayload ("AutoCAD\net48\" + $file.Name)) -Force
        }
    }
    if ($acadNet8Dll) {
        $acad8Dir = Split-Path $acadNet8Dll
        New-Item -ItemType Directory -Force -Path (Join-Path $stagePayload "AutoCAD\net8") | Out-Null
        foreach ($file in Get-ChildItem (Join-Path $acad8Dir "*.dll"), (Join-Path $acad8Dir "*.json") -ErrorAction SilentlyContinue) {
            Copy-Item $file.FullName (Join-Path $stagePayload ("AutoCAD\net8\" + $file.Name)) -Force
        }
    }

    if ($Install) {
        $installPayload = Join-Path $InstallRoot "Revit$year"
        New-Item -ItemType Directory -Force -Path $installPayload | Out-Null
        Copy-Item (Join-Path $stagePayload "*") $installPayload -Recurse -Force
        $assemblyPath = Join-Path $installPayload $dllName
        $addinText = $templateText.Replace("%%ASSEMBLY_PATH%%", $assemblyPath)
        $addinsDir = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year"
        New-Item -ItemType Directory -Force -Path $addinsDir | Out-Null
        Set-Content -Path (Join-Path $addinsDir "SheetMerge.addin") -Value $addinText -Encoding UTF8
        $summary.Add("Revit $year : INSTALLED -> $assemblyPath")
    }
    else {
        $assemblyPath = Join-Path $stagePayload $dllName
        $addinText = $templateText.Replace("%%ASSEMBLY_PATH%%", $assemblyPath)
        Set-Content -Path (Join-Path $stageRoot "SheetMerge.addin") -Value $addinText -Encoding UTF8
        $summary.Add("Revit $year : STAGED  -> $stageRoot (re-run with -Install to deploy)")
    }
}

Write-Host ""
Write-Host "=== SheetMerge build summary ==="
foreach ($line in $summary) { Write-Host "  $line" }
Write-Host ""
Write-Host "Notes:"
Write-Host "  * Restart Revit after installing so the SheetMerge tab appears."
Write-Host "  * Merging needs full AutoCAD 2023+ on the same PC (not AutoCAD LT)."
Write-Host "  * Logs: %APPDATA%\SheetMerge\logs"
