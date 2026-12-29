# SheetMerge design rules

Implemented from the UI/UX specification (Draft 1, 29 December 2026) and the Stitch
mock-up. The Stitch HTML is a visual reference only; the shipped window is native WPF,
as the specification's handoff section requires.

- **Platform:** Windows desktop plugin dialog, 1200×760 (minimum 1000×650), resizable;
  the preview column shrinks first.
- **Style:** clean, dense, professional engineering tool. Flat, thin borders, no gradients,
  no hero images. Corner radius 10–16px on panels, pill buttons, 32px-high fields.
- **Font:** Inter with Segoe UI fallback. Body 13px, section titles 15px semibold,
  mono (Consolas/Spline Sans Mono) for sheet numbers, paths and file names.
- **Colours (from the mock-up theme):**
  background `#E8EFFD`, panel `#FFFFFF`, border `#DCE2F0`, text `#1F2430`,
  secondary text `#586174`, primary plum `#2C153B`, lavender `#EAD6FF`, sky `#D4EBFF`,
  preview canvas `#1B1524`, success `#1E8E5A`, warning `#B7791F`, error `#BA1A1A`.
  (The spec's generic blue primary `#1F6FEB` was superseded by the Stitch mock-up's plum
  primary, which the screenshots show.)
- **Layout:** one window read left to right — Sheets (35 %) · Output (30 %) · Preview (35 %).
  Header: app icon + name, Revit version badge, project file name, Preset dropdown,
  Save preset, Settings. Footer: "Layers and colours match Revit export", Cancel, and the
  single primary action **Export N sheets**.
- **Screens:** Main → Pre-flight check (modal, only when there are problems) → Progress
  (3 steps, per-sheet status, elapsed time, Cancel) → Result (summary, Open DWG primary,
  Open folder, View report, Retry failed when applicable). Settings is a tabbed dialog
  (Defaults / AutoCAD / Licence / About).
- **Interaction:** Shift-click range selection, Space toggles, drag rows to reorder
  (preview updates immediately), Enter exports, Esc closes or cancels a running export.
  Status is always icon + text, never colour alone. Focus rings remain visible.
- **Safe defaults:** DWG 2007, last-used folder/preset/setup, Auto gap off (250 mm),
  Real size + Both + Row (IFC Tender preset), 4 items per row in Grid.
- **Preview:** dark canvas, white tiles with sheet numbers (screen overlay only),
  "Numbers are preview-only" note, gap readout, zoom − / % / + / Fit.
