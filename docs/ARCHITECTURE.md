# SheetMerge architecture & crash-safety

## Pipeline

```
Revit (UI thread)                         AutoCAD (child proc)          Files
─────────────────                         ────────────────────          ─────
ExportCommand (ReadOnly)
  └─ MainWindow (modal WPF)
       └─ ExportOrchestrator
            ├─ Stage 1: RevitDwgExporter ── Document.Export ───────────► %TEMP%\SheetMerge\<run>\000_A-101_….dwg
            │     (per sheet, guarded, validated)
            ├─ Manifest (JSON) ────────────────────────────────────────► manifest.json
            ├─ Stage 2: MergeProcessRunner ── accoreconsole.exe ──────► SHEETMERGE_MERGE
            │        (poll-wait, timeout, kill-tree)                     └─ DwgMerger (host = copy of sheet 1)
            │                                                              ├─ clone styles/blocks/entities/layouts
            │                                                              ├─ audit + layer check + bind xrefs
            │                                                              └─ SaveAs <chosen DWG version> ──► user folder\<name>.dwg
            ├─ Stage 3: verify counts, write report ───────────────────► <name>_Report.html
            └─ Cleanup temp workspace (success only)
```

Hand-off between processes is two JSON files (`manifest.json` in, `merge-result.json`
out) using the shared `SheetMerge.Core` contracts — no UI, no shared memory, no Revit
objects cross the boundary.

## Module map

| File | Responsibility |
|---|---|
| `Core/Arrangement.cs` | Tile placement maths (row/column/grid, gap incl. auto 10 %). Used identically by the preview and the merger so preview = output. |
| `Core/Naming.cs` | Layout-name sanitising (AutoCAD-forbidden chars), de-duplication, file-name templates, discipline mapping. |
| `Core/SettingsStore.cs`, `Core/JsonStore.cs` | Settings/presets/manifest/result persistence under `%APPDATA%\SheetMerge` (per-user, survives updates) and atomic temp-file saves. |
| `Core/Preflight.cs` | Pre-export checks: selection, folder writable/creatable, output locked/exists, AutoCAD missing, no title block, mixed scales, illegal name chars. |
| `Core/ReportWriter.cs` | Self-contained HTML check report. |
| `Core/FileLogger.cs` | Thread-safe, flushed-per-line, never-throwing logger. |
| `Revit.Shared/RevitSheetReader.cs` | Lists ViewSheets with title-block size estimate and viewport scales (largest viewport = main). Placeholders excluded. |
| `Revit.Shared/RevitDwgExporter.cs` | Per-sheet `Document.Export` with the chosen setup (`DWGExportOptions.GetPredefinedOptions`), mm units, `MergedViews=false`; validates output (exists, size, `AC10` header). |
| `Revit.Shared/AutoCadLocator.cs` | Finds `accoreconsole.exe`: Settings override → standard folders (2023–2026) → registry (read-only). Rejects LT flavours, picks newest ≥ 2023, selects net48/net8 plug-in flavour. |
| `Revit.Shared/MergeProcessRunner.cs` | Writes the accoreconsole script (`setenv` + `NETLOAD` + command), starts the process, polls with timeout/cancellation, kills the tree on cancel/timeout, captures the log. |
| `Revit.Shared/ExportOrchestrator.cs` | Stage sequencing, per-sheet status events, fallback to separate DWGs, report assembly, temp-workspace lifecycle. |
| `AutoCAD.Shared/DwgMerger.cs` | The merge itself (see fidelity rules below). |

## Scale modes

- **Paper size:** sheet content is placed exactly as Revit exported it (factor 1).
- **Real size:** factor = main (largest-area) viewport scale denominator, read in Revit.
  Model objects are scaled by that factor about the origin, then translated so the tile
  corner lands on its arranged origin. Title blocks scale up with the sheet (they become
  the tile frame). Layouts stay at paper size; their viewports are moved/scaled with the
  model tile so they still show the right drawing. Other viewport scales on the sheet are
  reported — they cannot all be 1:1 after flattening.

Tile sizes are **measured from the DWG extents** by the merger; Revit's title-block size
is only a preview estimate and a warning signal.

## Merge fidelity rules (spec §4)

- Host drawing = copy of the first exported sheet → starting layers/styles are untouched
  Revit output. The merger creates no layers.
- Later sheets: same-named layers/linetypes/text styles/dim styles are skipped (first
  definition wins — identical under one export setup); missing ones are cloned.
- Block definitions are cloned with `DuplicateRecordCloning.MangleName`: a clash renames
  the incoming block instead of overwriting the one earlier tiles reference.
- Model objects are cloned with a dedicated mapping and only objects that land directly
  in Model Space are transformed — entities inside block definitions are never moved.
- Layouts: created via `LayoutManager`, contents cloned from the source layout block,
  page-setup fields copied property-by-property (each guarded), viewports adjusted.
- Verification: `Database.Audit()`, final layer list vs union of exported layers
  (missing/extra reported), layout count, file size; xrefs bound if any slipped through;
  raster images copied beside the DWG (DWG cannot embed rasters), missing fonts/images listed.

## Crash-safety rules (the important part)

1. **Read-only Revit access.** The command is `[Transaction(TransactionMode.ReadOnly)]`
   and never starts a transaction, calls `Regenerate`, or touches element parameters.
   Export cannot dirty the model; closing the project never prompts because of us.
2. **UI-thread confinement.** Every Revit API callable runs on the thread that owns the
   modal window (Revit's UI thread). The export loop is synchronous per sheet with a
   `DispatcherPriority.Background` pump between sheets for repaint/cancel. Worker threads
   only wait on the child process and do file I/O on plain data — no `Element` ever
   crosses threads.
3. **Process isolation.** AutoCAD runs as `accoreconsole.exe` child. Its crash, hang
   (timeout kill) or licence failure cannot take Revit down with it.
4. **Startup can never fail Revit.** `OnStartup` catches everything, logs, and returns
   `Succeeded`. Ribbon creation tolerates an existing tab/panel (reloads).
5. **Per-sheet isolation.** Export and merge each wrap every sheet in try/catch +
   transaction abort. Partial temp DWGs are deleted (only inside the run's own temp
   folder — path-checked) and validated by header before the merger trusts them.
6. **No dialogs from the plug-in.** The AutoCAD side never shows UI (headless prompts
   hang accoreconsole); it always writes `merge-result.json`, even on failure.
7. **Temp hygiene.** Unique `%TEMP%\SheetMerge\<timestamp-guid>` per run; deleted only
   after full success (and only under that root, prefix-checked); kept after failure
   with the path in the result view and report.
8. **Settings never break startup.** Corrupt/missing JSON falls back to defaults;
   saves are atomic (temp + replace); licence check is behind `AppSettings.LicenceCheckEnabled`
   and off in the office build.
9. **Logging everywhere, throwing nowhere (infrastructure).** Logger and stores swallow
   their own errors and report via return values; the command layer reports to the user
   with a friendly message and returns `Cancelled` instead of propagating.

## Known limitations (documented, by design or by platform)

- Merging needs full AutoCAD 2023+. Without it: separate DWGs (by design fallback).
- Real-size mode puts only the main viewport at 1:1 on mixed-scale sheets (spec §5).
- Raster images stay external files (a DWG limitation): they are copied beside the DWG
  and listed; truly missing images are reported, not hidden.
- Preview tile sizes are estimates from title-block dimensions; the merger measures
  real DWG extents, so preview is indicative (arrangement, order and gaps are exact).
- Revit 2027: the project targets .NET 10; the all-users add-in folder changed in 2027,
  but SheetMerge installs per-user (`%APPDATA%`), which remains supported.
