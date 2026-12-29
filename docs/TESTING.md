# SheetMerge test checklist (Windows + Revit + AutoCAD)

These tests need a machine with Revit and full AutoCAD installed — they cannot run in
the Linux sandbox where the code was written. Run the automated tests first, then walk
this checklist once per Revit version (2023–2026; 2027 when available).

## Automated

```powershell
dotnet test tests\SheetMerge.Core.Tests
```

Covers: arrangement maths (row/column/grid, auto gap, no overlap), layout-name rules,
file-name templates, discipline mapping, JSON round-trip/fallback, built-in preset
defaults, pre-flight blocking and locked-file detection.

## Build & install

- [ ] `tools\build.ps1 -Install` builds without warnings that indicate missing references;
      summary shows INSTALLED for each Revit version present on the PC.
- [ ] Revit starts normally (no add-in error dialog); **SheetMerge** tab → **SheetMerge**
      button visible with icon.
- [ ] With the add-in files temporarily broken (rename the DLL), Revit still starts
      (OnStartup must succeed) — then restore.

## Spec acceptance criteria (product spec §10)

Use a small project (≥ 3 sheets, one with a title block, one schedule sheet):

- [ ] Select 14 sheets → one DWG with 14 tiles in Model Space starting at (0,0) and
      14 layouts named after the Revit sheets.
- [ ] No external references remain (`XREF` shows none); DWG opens in AutoCAD 2023+
      with **no audit errors** (`AUDIT` clean).
- [ ] Layer list in the merged DWG equals the layer list from a manual DWG export of
      the same sheets with the same setup — no added/prefixed/renamed layers; colours
      and linetypes match. (The report's layer check says Passed.)
- [ ] A known wall dimension on a 1:50 plan measures correctly (true mm) in Real size mode.
- [ ] Output is saved in DWG 2007 by default, in the chosen folder, with the chosen name.
- [ ] Works in each Revit version 2023–2026 (and 2027 when released).

## Modes & arrangement

- [ ] Layouts only: Model Space empty, layouts complete.
- [ ] Model Space only: no paper layouts besides Model.
- [ ] Both: tiles + named layouts.
- [ ] Row / Column / Grid (items per row 1, 2, 4) — tiles never overlap; gap honoured;
      Auto gap ≈ 10 % of widest tile; preview matches the result.
- [ ] Paper size mode: sheet frames at exported paper size.
- [ ] Reorder by dragging updates the preview immediately; selection survives reordering.

## UI behaviour (UI spec §6–7)

- [ ] No sheets in project → friendly message, Revit unaffected.
- [ ] Nothing selected → Export disabled with "Select at least one sheet".
- [ ] AutoCAD not found (simulate by clearing the path) → banner + Locate; export still
      produces separate DWGs and says so.
- [ ] Unwritable folder → inline error + pre-flight blocks.
- [ ] Shift-click selects a range; Space toggles; Enter exports; Esc cancels/closes.
- [ ] Window resizes to minimum 1000×650 without losing controls; preview shrinks first.

## Error handling (spec §9)

- [ ] Sheet name with `:` `/` `?` etc → layout name sanitised, noted in report; Revit name unchanged.
- [ ] Duplicate sheet names → layout suffixes (2), (3).
- [ ] Output DWG open in AutoCAD → blocking pre-flight error; close it or rename → Continue works.
- [ ] Output exists → overwrite warning; after confirming, file replaced.
- [ ] One deliberately broken sheet (e.g. delete its temp DWG mid-run is hard; alternatively
      export a placeholder-only view) → run completes for the rest; Retry failed reuses
      successful temp files.
- [ ] Sheet with very large coordinates (link far from origin) → warning; tile lands near origin.
- [ ] Missing font / missing raster image → listed in report; images that exist are copied
      beside the DWG.
- [ ] Cancel during Revit export and during AutoCAD merge → clean stop, temp kept,
      Revit responsive, window closable afterwards.

## Stability (the critical requirement)

- [ ] Export 30 sheets from a real project: completes (target < 10 min on a mid-range PC),
      Revit UI responsive between sheets, no hang, no crash.
- [ ] Cancel mid-merge twice in a row; run again to success.
- [ ] Kill accoreconsole externally during a merge → Revit unaffected, result view shows
      the failure with separate-DWG fallback.
- [ ] Close Revit immediately after a successful export (no save prompt caused by SheetMerge —
      the model must be unmodified: check the document is not dirty).
- [ ] Run the export three times back-to-back with different presets; temp folders from
      successful runs are gone, the failed run's folder remains and is reported.
- [ ] Disconnect the network: full export works offline.

## Presets & settings

- [ ] Built-in presets appear (IFC Tender DWG 2007, Client Review 2013, Internal Coordination 2018).
- [ ] Save a preset with a sheet selection → reopen project → preset restores selection + settings.
- [ ] Settings → AutoCAD path override is honoured; clearing it re-detects.
- [ ] Settings survive closing/reopening Revit.

## Report

- [ ] HTML report opens; per-sheet status, layout names, tile sizes/origins, warnings,
      missing fonts/images, layer/audit checks, elapsed time all present and correct.
