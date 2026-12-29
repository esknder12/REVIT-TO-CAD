# SheetMerge — Revit sheets to one merged DWG

SheetMerge is a Windows add-in for Autodesk Revit that exports selected sheets and merges
them into **one DWG file**: every sheet becomes a tile in Model Space (side by side from
the origin, never overlapping) and also gets its own correctly named layout tab, all with
the same layers and colours as a normal Revit DWG export.

![SheetMerge main window](docs/images/main-window.png)

> The screenshot above is the design target from the UI specification. The shipped WPF
> window follows it: Sheets (left) · Output (middle) · Preview (right), preset tools in
> the header, Export in the footer.

## Highlights

- **One file, many drawings** — pick sheets (search, discipline filter, drag to reorder),
  choose Layouts / Model Space / Both, arrangement (Row, Column, Grid), gap and items per row.
- **Real size (1:1) or Paper size** — in Real size mode the main viewport of each sheet is
  placed at true size; other viewport scales are listed in the report.
- **Named layouts** — layout tabs keep your Revit sheet names; AutoCAD-forbidden characters
  are replaced and reported; duplicates get a suffix. Optional sheet-number prefix.
- **Layers and colours unchanged** — the merger adds no layers, prefixes or renames.
  Same-named layers combine into one; clashing blocks are renamed, never overwritten.
- **DWG 2007 by default** (also 2010 / 2013 / 2018), saved to a folder and file name you choose.
- **Presets** — IFC Tender Set, Client Review and Internal Coordination built in; your own
  presets (including the sheet selection) save to one JSON file.
- **Check report** — HTML report with per-sheet status, warnings, missing fonts/images,
  layer-check result, audit result and elapsed time.
- **Safe fallback** — without AutoCAD (or if the merge fails) you get one DWG per sheet
  instead of nothing.

## Requirements

| Component | Requirement |
|---|---|
| Revit | 2023, 2024, 2025, 2026 or 2027 (one add-in build per version) |
| AutoCAD | **2023 or later, full version** (AutoCAD LT cannot run the .NET merge plug-in) |
| Operating system | Windows 10/11 64-bit |
| Internet | Not needed at runtime — SheetMerge works fully offline |

## Get the EXE — `SheetMerge-Setup-1.0.13.exe`

The setup EXE has to be compiled on Windows (it bundles builds made against your
installed Revit/AutoCAD). One command on a PC with Revit + AutoCAD installed does
everything — build the add-ins, fetch Inno Setup if needed, compile the installer:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
```

Result: **`dist\installer\SheetMerge-Setup-1.0.13.exe`** — a single file you can send
to users. Double-clicking it installs SheetMerge for every Revit version found on
that PC (restart Revit afterwards).

Just want it on your own PC, no EXE? Skip the installer step:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1 -Install
```

**Or get the EXE from GitHub Actions (no local build):** the
`Build SheetMerge EXE` workflow (.github/workflows/build-installer.yml) builds on a
Windows runner and publishes `SheetMerge-Setup-1.0.13.exe` (~2 MB) as a [GitHub Release asset](https://github.com/esknder12/REVIT-TO-CAD/releases/tag/v1.0.13) — direct download: https://github.com/esknder12/REVIT-TO-CAD/releases/download/v1.0.13/SheetMerge-Setup-1.0.13.exe (also kept as a workflow artifact)
(open the run → Artifacts). That CI build contains the **Revit 2026** edition compiled
against NuGet API assemblies; use the local script above to build every Revit version
you have installed.

Manual alternative: run `tools\build.ps1` (staging only), then open
`installer\SheetMerge.iss` in Inno Setup 6 and compile.

## Install (end users)

1. Close Revit and AutoCAD.
2. Run `SheetMerge-Setup-1.0.13.exe` (built by the developer — see below), **or** use the
   developer install: `powershell -ExecutionPolicy Bypass -File tools\build.ps1 -Install`.
3. Start Revit. A **SheetMerge** ribbon tab appears next to the Add-Ins tab.
4. Click **SheetMerge** on the ribbon, pick sheets, check the preview, click Export.

Uninstall: remove the app via Windows Settings (installer build), or delete
`%APPDATA%\Autodesk\Revit\Addins\<version>\SheetMerge.addin` (developer install).
Your presets and settings stay in `%APPDATA%\SheetMerge` either way.

## Use

1. **Sheets** — tick the sheets to export. Search by number/name, filter by discipline,
   Shift-click for a range, Space toggles the focused sheet, drag `⠿` rows to set order.
2. **Output** — choose Layouts / Model Space / Both; Row / Column / Grid with gap
   (or Auto = 10 % of the widest tile) and items per row; Real size or Paper size;
   the Revit DWG export setup stored in your project; DWG version; folder and file name
   (tokens `{project} {preset} {date} {count}`).
3. **Preview** — the dark canvas shows the tile grid at the chosen arrangement
   (numbers on tiles are preview-only). Zoom with − / + or Fit.
4. **Export** — a pre-flight check lists problems first (output file already open,
   unwritable folder, illegal sheet-name characters, mixed viewport scales, AutoCAD
   missing…). The progress view shows the three stages; Esc or Cancel stops cleanly.
5. **Result** — open the DWG, its folder or the report; retry failed sheets reuses the
   already-exported temporary DWGs instead of starting again.

## Build (developers)

Prerequisites on the build PC: Visual Studio 2022 with *Desktop development with .NET*,
the .NET 8 SDK (Revit/AutoCAD 2025+), the .NET Framework 4.8 targeting pack
(Revit/AutoCAD 2023–2024) and the .NET 10 SDK (Revit 2027). Revit and/or AutoCAD must be
installed for their API assemblies (`RevitAPI.dll`, `AcDbMgd.dll`, …).

```powershell
# Build every installed Revit edition + stage under dist\, and install for this user:
powershell -ExecutionPolicy Bypass -File tools\build.ps1 -Install

# Only some versions:
powershell -ExecutionPolicy Bypass -File tools\build.ps1 -RevitVersions 2025,2026

# Unit tests for the shared core (arrangement maths, naming, presets, pre-flight):
dotnet test tests\SheetMerge.Core.Tests
```

Then optionally compile `installer\SheetMerge.iss` with Inno Setup 6 to produce the
single-file setup executable. Release builds should be code-signed before distribution.

### Solution layout

| Project | Target | Purpose |
|---|---|---|
| `SheetMerge.Core` | netstandard2.0 | Pure data + maths: arrangement engine, naming rules, presets/settings JSON, pre-flight checks, report writer, logging. No Revit/AutoCAD references. |
| `SheetMerge.Revit.Shared` | — (sources) | The add-in itself: ribbon app, command, sheet reader, DWG exporter, orchestrator, WPF UI (main window, pre-flight, progress/result, settings). |
| `SheetMerge.Revit2023/2024` | .NET Framework 4.8 | Thin per-version projects compiling the shared sources against Revit 2023/2024. |
| `SheetMerge.Revit2025/2026` | .NET 8 (windows) | Same, for Revit 2025/2026. |
| `SheetMerge.Revit2027` | .NET 10 (windows) | Same, for Revit 2027. |
| `SheetMerge.AutoCAD.Shared` | — (sources) | Headless AutoCAD merge plug-in (`SHEETMERGE_MERGE` command): clones sheets into the master DWG. |
| `SheetMerge.AutoCAD2023` / `SheetMerge.AutoCAD2025` | net48 / net8 | Merge plug-in builds deployed under `AutoCAD\net48\` and `AutoCAD\net8\` beside the add-in; the right flavour is picked from the detected AutoCAD version. |
| `SheetMerge.Core.Tests` | net8 (xUnit) | Unit tests for the core. |

## How it works (three stages)

1. **Export (inside Revit).** For each selected sheet, `Document.Export` writes one
   temporary DWG with the chosen Revit DWG export setup, in millimetres, with views
   flattened (`MergedViews = false`) so the file is self-contained — no external
   references. The Revit model is only read, never modified.
2. **Merge (separate AutoCAD process).** The add-in launches `accoreconsole.exe`
   headlessly with a generated script that `NETLOAD`s the merge plug-in. The plug-in
   opens a copy of the first sheet DWG as the host drawing, then clones every other
   sheet's styles, blocks, Model Space objects (translated/scaled into its tile) and
   layouts (renamed to the sheet names, page setups copied, viewports moved with their
   tile) into it. Layers/styles are never added or renamed; clashing blocks are renamed.
3. **Verify.** The plug-in audits the drawing, compares the final layer list with the
   union of the exported layers, copies referenced raster images beside the DWG
   (missing ones are reported), binds any stray external references, and saves the
   file in the chosen DWG version. The add-in then writes the HTML report.

If AutoCAD is not found or the merge process fails, stage 1's DWGs are copied to your
output folder as individual files and the temporary files are kept so you can retry —
you always end up with usable drawings.

## Crash-safety design

Revit must stay stable with this add-in installed. The full rationale is in
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md); in short:

- The command runs with `TransactionMode.ReadOnly` and opens **no transaction** — the
  model cannot be dirtied, so Revit never prompts to save on close because of SheetMerge.
- All Revit API calls happen on the Revit UI thread (the modal window). Background work
  is limited to waiting on the AutoCAD child process and file I/O on plain data.
- The merge runs in a **separate AutoCAD process**: a fault there cannot take Revit down.
- Every stage boundary is guarded; one failed sheet never stops the run; `OnStartup`
  always succeeds so a broken install cannot block Revit from starting.
- Temporary files live in a unique folder under `%TEMP%\SheetMerge`, are validated
  (DWG header, size) before use, removed after success and kept after failure.
- Everything is logged to `%APPDATA%\SheetMerge\logs\SheetMerge-YYYYMMDD.log`.

## Documentation

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — pipeline, module map, crash-safety rules.
- [docs/TESTING.md](docs/TESTING.md) — Windows test checklist mapped to the specification's
  acceptance criteria (run this on a machine with Revit + AutoCAD before release).
- [docs/DESIGN.md](docs/DESIGN.md) — UI design rules this window was built to.

## Troubleshooting

| Symptom | Fix |
|---|---|
| No SheetMerge tab in Revit | Re-run the installer/`build.ps1 -Install` for that Revit version; check `%APPDATA%\Autodesk\Revit\Addins\<version>\SheetMerge.addin` exists and its `<Assembly>` path exists; restart Revit. |
| "AutoCAD not found" banner | Install full AutoCAD 2023+ (not LT), or set the accoreconsole path in Settings → AutoCAD → Change. Separate DWGs are still exported meanwhile. |
| Export button says "Select at least one sheet" | Tick sheets on the left. Placeholder sheets are ignored (count shown in the footer). |
| Output file is open error | Close the DWG in AutoCAD, or change the file name, then Continue. |
| Wrong tile sizes in Real size mode | Check the sheet's main (largest) viewport scale — that sets the tile scale. Mixed-scale sheets are flagged in pre-flight and the report. |
| Layers look different from a manual export | Use the same Revit DWG export setup as your manual export (Output → Revit DWG export setup). The report's layer check tells you if anything differed. |
| Something failed | Temp DWGs are kept (path in the result view/report) and the log is in `%APPDATA%\SheetMerge\logs`. Send both with a bug report. |

## Licence

MIT — see [LICENSE](LICENSE). Autodesk, Revit and AutoCAD are trademarks of Autodesk,
Inc. SheetMerge is not affiliated with Autodesk. Before selling, review Autodesk's terms
for applications using the AutoCAD core console and sign the installer.
