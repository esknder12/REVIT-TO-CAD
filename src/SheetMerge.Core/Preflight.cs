using System;
using System.Collections.Generic;
using System.IO;

namespace SheetMerge.Core
{
    /// <summary>Everything the pre-flight check needs, as plain data.</summary>
    public class PreflightContext
    {
        public int TotalSheetsInProject;
        public List<SheetSelectionInfo> SelectedSheets;
        public string OutputFolder;
        public string OutputFilePath;
        public bool AutoCadFound;
        public string AutoCadLabel;
        /// <summary>Layout names already assigned to the selected sheets, in order.</summary>
        public List<string> PlannedLayoutNames;
    }

    /// <summary>
    /// Pre-flight checks from the specification: problems are shown before export in plain
    /// language. Errors block the run; warnings let the user continue.
    /// </summary>
    public static class PreflightChecker
    {
        public static List<PreflightIssue> Check(PreflightContext ctx)
        {
            List<PreflightIssue> issues = new List<PreflightIssue>();
            if (ctx == null) return issues;

            int selectedCount = ctx.SelectedSheets == null ? 0 : ctx.SelectedSheets.Count;

            if (ctx.TotalSheetsInProject <= 0)
            {
                issues.Add(PreflightIssue.Error("NoSheets",
                    "No sheets in this project",
                    "SheetMerge could not find any ViewSheet elements in the active Revit project.",
                    "Create sheets in Revit first, then run SheetMerge again."));
                return issues;
            }

            if (selectedCount == 0)
            {
                issues.Add(PreflightIssue.Error("NothingSelected",
                    "No sheets selected",
                    "Select at least one sheet before exporting.",
                    "Tick one or more sheets in the Sheets list."));
            }

            // Output folder: must exist (or be creatable) and be writable.
            string folder = (ctx.OutputFolder ?? string.Empty).Trim();
            if (folder.Length == 0)
            {
                issues.Add(PreflightIssue.Error("NoFolder",
                    "No output folder chosen",
                    "SheetMerge does not know where to save the DWG file.",
                    "Browse to a folder and try again."));
            }
            else if (!Directory.Exists(folder))
            {
                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch (Exception ex)
                {
                    issues.Add(PreflightIssue.Error("FolderNotCreatable",
                        "Output folder cannot be created",
                        "'" + folder + "' could not be created (" + ex.Message + ").",
                        "Choose a different folder."));
                }
            }

            if (folder.Length > 0 && Directory.Exists(folder) && !IsFolderWritable(folder))
            {
                issues.Add(PreflightIssue.Error("FolderNotWritable",
                    "Output folder is not writable",
                    "SheetMerge cannot write to '" + folder + "'. The DWG and its report would not be saved.",
                    "Browse to a folder you can write to (for example your Documents folder)."));
            }

            // Existing / locked output file.
            string outputPath = (ctx.OutputFilePath ?? string.Empty).Trim();
            if (outputPath.Length > 0 && File.Exists(outputPath))
            {
                if (IsFileLocked(outputPath))
                {
                    issues.Add(PreflightIssue.Error("OutputOpen",
                        "Output file is already open",
                        "'" + outputPath + "' appears to be open in AutoCAD (or another program has it locked).",
                        "Close the file in AutoCAD, or change the file name, then continue."));
                }
                else
                {
                    issues.Add(PreflightIssue.Warn("OutputExists",
                        "Output file already exists",
                        "'" + outputPath + "' will be overwritten when you continue.",
                        "Choose a new file name if you want to keep the current file."));
                }
            }

            // AutoCAD missing: not fatal. The user can still export separate DWGs.
            if (!ctx.AutoCadFound && selectedCount > 0)
            {
                issues.Add(PreflightIssue.Warn("AutoCadNotFound",
                    "AutoCAD was not found on this computer",
                    "SheetMerge merges drawings with the AutoCAD core console (AutoCAD 2023 or later). Without it, you can still export one DWG per sheet, but they will not be merged into a single file." + (string.IsNullOrEmpty(ctx.AutoCadLabel) ? string.Empty : " (" + ctx.AutoCadLabel + ")"),
                    "Install AutoCAD 2023 or later, or use Settings to point SheetMerge at accoreconsole.exe. Continuing exports separate DWGs only."));
            }

            // Per-sheet warnings.
            if (ctx.SelectedSheets != null)
            {
                for (int i = 0; i < ctx.SelectedSheets.Count; i++)
                {
                    SheetSelectionInfo sheet = ctx.SelectedSheets[i];
                    if (sheet == null) continue;

                    if (!sheet.HasTitleBlock)
                    {
                        issues.Add(PreflightIssue.WarnForSheet("NoTitleBlock", sheet.SheetNumber,
                            "Sheet has no title block",
                            "Tile size will be taken from the drawing content extents instead of the title block.",
                            "No action needed unless the sheet looks wrong afterwards."));
                    }

                    if (sheet.ViewportScales != null && sheet.ViewportScales.Count > 1)
                    {
                        issues.Add(PreflightIssue.WarnForSheet("MixedScales", sheet.SheetNumber,
                            "Sheet has viewports at different scales (" + JoinScales(sheet.ViewportScales) + ")",
                            "In Real size mode only the largest viewport is placed at 1:1; the other views keep their relative size, so they will not all measure 1:1.",
                            "Use Paper size mode if every view must keep its sheet scale."));
                    }
                }
            }

            // Illegal characters that will be replaced in layout names.
            if (ctx.SelectedSheets != null && ctx.PlannedLayoutNames != null)
            {
                int count = Math.Min(ctx.SelectedSheets.Count, ctx.PlannedLayoutNames.Count);
                for (int i = 0; i < count; i++)
                {
                    SheetSelectionInfo sheet = ctx.SelectedSheets[i];
                    if (sheet == null) continue;
                    string planned = ctx.PlannedLayoutNames[i] ?? string.Empty;
                    string rawName = sheet.SheetName ?? string.Empty;
                    bool changed;
                    string sanitized = NameRules.SanitizeLayoutName(rawName, out changed);
                    if (changed && !string.Equals(planned, rawName, StringComparison.Ordinal) && planned.IndexOf(sanitized, StringComparison.Ordinal) < 0)
                    {
                        issues.Add(PreflightIssue.WarnForSheet("IllegalLayoutChars", sheet.SheetNumber,
                            "Sheet name contains characters AutoCAD forbids",
                            "'" + rawName + "' will become '" + planned + "' as a layout name. The Revit sheet name itself is not changed.",
                            "No action needed; the replacement is listed in the report."));
                    }
                }
            }

            return issues;
        }

        private static string JoinScales(List<int> scales)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < scales.Count; i++) parts.Add("1:" + scales[i]);
            return string.Join(", ", parts.ToArray());
        }

        /// <summary>True when <paramref name="path"/> exists and cannot be opened for writing (e.g. open in AutoCAD).</summary>
        public static bool IsFileLocked(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Probes writability with a uniquely named temporary file, removed immediately.</summary>
        public static bool IsFolderWritable(string folder)
        {
            string probe = null;
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
                probe = Path.Combine(folder, ".sheetmerge-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (FileStream fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0);
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { if (probe != null && File.Exists(probe)) File.Delete(probe); } catch { }
            }
        }
    }
}
