using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    public class SheetExportOutcome
    {
        public SheetManifestEntry Entry;
        public bool Success;
        public string Error;

        public SheetExportOutcome()
        {
            Entry = new SheetManifestEntry();
            Error = string.Empty;
        }
    }

    /// <summary>
    /// Stage 1 of the pipeline: one temporary DWG per sheet via Document.Export.
    /// MUST be called on the Revit UI thread. The document is only read (export never
    /// modifies the model), each sheet is isolated in its own try/catch, and every
    /// produced file is validated before it is trusted by the merger.
    /// </summary>
    public static class RevitDwgExporter
    {
        /// <summary>Names of the DWG/DXF export setups stored in the document (for the UI dropdown).</summary>
        public static List<string> ListExportSetups(Document doc)
        {
            List<string> names = new List<string>();
            if (doc == null) return names;
            try
            {
                IList<string> listed = ExportDWGSettings.ListNames(doc);
                if (listed != null)
                {
                    foreach (string n in listed)
                    {
                        if (!string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("RevitDwgExporter: ExportDWGSettings.ListNames failed: " + ex.Message);
            }
            if (names.Count == 0)
            {
                try
                {
                    FilteredElementCollector collector = new FilteredElementCollector(doc);
                    ICollection<Element> elements = collector.OfClass(typeof(ExportDWGSettings)).ToElements();
                    foreach (Element el in elements)
                    {
                        string n = el == null ? null : el.Name;
                        if (!string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("RevitDwgExporter: setup element lookup failed: " + ex.Message);
                }
            }
            names.Sort(StringComparison.OrdinalIgnoreCase);
            return names;
        }

        /// <summary>
        /// Exports one sheet to the temp folder and builds its manifest entry.
        /// Never throws: failures are returned in the outcome so the run can continue.
        /// </summary>
        public static SheetExportOutcome ExportSheet(
            Document doc,
            SheetSelectionInfo sheet,
            string setupName,
            string tempFolder,
            int index,
            OutputMode outputMode,
            ScaleMode scaleMode,
            bool layoutsUseSheetNumberPrefix,
            ISet<string> usedLayoutNames,
            CancellationToken cancellationToken)
        {
            SheetExportOutcome outcome = new SheetExportOutcome();
            SheetManifestEntry entry = outcome.Entry;
            entry.Index = index;
            entry.ElementId = sheet.ElementId;
            entry.SheetNumber = sheet.SheetNumber;
            entry.SheetName = sheet.SheetName;
            entry.PaperWidthMm = sheet.PaperWidthMm;
            entry.PaperHeightMm = sheet.PaperHeightMm;
            entry.MainViewportScale = sheet.MainViewportScale;
            entry.IncludeLayout = outputMode != OutputMode.ModelSpaceOnly;
            entry.IncludeModelSpace = outputMode != OutputMode.LayoutsOnly;

            try
            {
                if (cancellationToken != null && cancellationToken.IsCancellationRequested)
                {
                    outcome.Error = "Cancelled before export.";
                    return outcome;
                }
                if (doc == null) { outcome.Error = "No active Revit document."; return outcome; }
                if (sheet == null) { outcome.Error = "Sheet information was missing."; return outcome; }

                // Layout name: sheet name as written, AutoCAD-forbidden characters replaced.
                bool changed;
                string desired = NameRules.SanitizeLayoutName(sheet.SheetName, out changed);
                if (changed)
                {
                    entry.Warnings.Add("Sheet name '" + sheet.SheetName + "' contains characters AutoCAD forbids in layout names; the layout is named '" + desired + "'. The Revit sheet name is unchanged.");
                }
                if (layoutsUseSheetNumberPrefix && !string.IsNullOrEmpty(sheet.SheetNumber))
                {
                    bool changed2;
                    string prefixed = NameRules.SanitizeLayoutName(sheet.SheetNumber + " - " + desired, out changed2);
                    desired = prefixed;
                }
                string layoutName = NameRules.MakeUniqueLayoutName(desired, usedLayoutNames);
                if (!string.Equals(layoutName, desired, StringComparison.Ordinal))
                {
                    entry.Warnings.Add("Another sheet already uses the layout name '" + desired + "'; this sheet's layout was named '" + layoutName + "'.");
                }
                entry.LayoutName = layoutName;

                // Scale factor: paper mm -> output mm.
                if (scaleMode == ScaleMode.RealSize)
                {
                    if (sheet.MainViewportScale > 0)
                    {
                        entry.ScaleFactor = sheet.MainViewportScale;
                    }
                    else
                    {
                        entry.ScaleFactor = 1.0;
                        entry.Warnings.Add("Main viewport scale could not be read; this sheet is exported at paper size even in Real size mode.");
                    }
                    if (sheet.ViewportScales != null)
                    {
                        for (int i = 0; i < sheet.ViewportScales.Count; i++)
                        {
                            int s = sheet.ViewportScales[i];
                            if (s != entry.MainViewportScale && s > 0)
                            {
                                entry.OtherViewportScales.Add(s);
                            }
                        }
                    }
                    if (entry.OtherViewportScales.Count > 0)
                    {
                        entry.Warnings.Add("This sheet has viewports at other scales; only the main viewport (1:" + sheet.MainViewportScale + ") is at 1:1 in the merged file.");
                    }
                }
                else
                {
                    entry.ScaleFactor = 1.0;
                }
                if (!sheet.HasTitleBlock)
                {
                    entry.Warnings.Add("Sheet has no title block; its tile size is taken from the drawing content extents.");
                }

                // Temporary DWG file name (unique, inside the run's temp workspace only).
                string baseName = SanitizeForTempFile(index, sheet.SheetNumber, sheet.SheetName);
                string tempFileName = baseName + ".dwg";
                string tempPath = Path.Combine(tempFolder, tempFileName);
                entry.SourceDwgPath = tempPath;

                ElementId sheetId = ElementIdHelper.FromInt64(sheet.ElementId);
                if (!ElementIdHelper.IsValid(sheetId))
                {
                    outcome.Error = "Sheet element id is invalid; the sheet may have changed since the list was read. Reopen SheetMerge and try again.";
                    return outcome;
                }

                DWGExportOptions options = CreateExportOptions(doc, setupName, entry);
                try
                {
                    List<ElementId> viewSet = new List<ElementId>();
                    viewSet.Add(sheetId);
                    bool ok = doc.Export(tempFolder, tempFileName, viewSet, options);
                    if (!ok)
                    {
                        outcome.Error = "Revit reported the DWG export did not complete.";
                        DeleteIfInside(tempPath, tempFolder);
                        return outcome;
                    }
                }
                finally
                {
                    SafeDispose(options);
                }

                string validationError;
                if (!ValidateDwgFile(tempPath, out validationError))
                {
                    outcome.Error = validationError;
                    DeleteIfInside(tempPath, tempFolder);
                    return outcome;
                }

                outcome.Success = true;
                Log.Info("Exported sheet " + sheet.SheetNumber + " -> " + tempPath + " (layout '" + layoutName + "', scale factor " + entry.ScaleFactor + ")");
                return outcome;
            }
            catch (Exception ex)
            {
                Log.Error("RevitDwgExporter: export failed for sheet " + (sheet == null ? "?" : sheet.SheetNumber) + ".", ex);
                outcome.Error = "Export failed: " + ex.Message;
                try
                {
                    if (!string.IsNullOrEmpty(entry.SourceDwgPath)) DeleteIfInside(entry.SourceDwgPath, tempFolder);
                }
                catch { }
                return outcome;
            }
        }

        private static DWGExportOptions CreateExportOptions(Document doc, string setupName, SheetManifestEntry entry)
        {
            DWGExportOptions options = null;
            if (!string.IsNullOrEmpty(setupName))
            {
                try
                {
                    options = DWGExportOptions.GetPredefinedOptions(doc, setupName);
                    if (options == null)
                    {
                        entry.Warnings.Add("The Revit DWG export setup '" + setupName + "' was not found in this document; Revit default settings were used instead.");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("RevitDwgExporter: GetPredefinedOptions('" + setupName + "') failed: " + ex.Message);
                    entry.Warnings.Add("The Revit DWG export setup '" + setupName + "' could not be loaded (" + ex.Message + "); Revit default settings were used instead.");
                    options = null;
                }
            }
            if (options == null)
            {
                options = new DWGExportOptions();
            }

            // One self-contained DWG per sheet: MergedViews = false keeps every view's
            // geometry flattened into the file instead of referencing external view files,
            // so the merged result contains no external references.
            try { options.MergedViews = false; } catch (Exception ex) { Log.Warn("Could not set MergedViews: " + ex.Message); }
            // Coordinates are millimetres everywhere downstream (gap, tiles, preview).
            try { options.TargetUnit = ExportUnit.Millimeter; } catch (Exception ex) { Log.Warn("Could not set TargetUnit: " + ex.Message); }
            try { options.SharedCoords = false; } catch (Exception ex) { Log.Warn("Could not set SharedCoords: " + ex.Message); }
            // FileVersion is intentionally left as the setup defines it: the temp files are
            // intermediates, and the merger saves the final file in the user's chosen version.
            return options;
        }

        public static bool ValidateDwgFile(string path, out string error)
        {
            error = string.Empty;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    error = "The exported DWG file was not created.";
                    return false;
                }
                FileInfo info = new FileInfo(path);
                if (info.Length < 128)
                {
                    error = "The exported DWG file is unexpectedly small (" + info.Length + " bytes); it was discarded.";
                    return false;
                }
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] header = new byte[6];
                    int read = fs.Read(header, 0, header.Length);
                    string signature = read >= 6 ? Encoding.ASCII.GetString(header, 0, 6) : string.Empty;
                    if (!signature.StartsWith("AC10", StringComparison.Ordinal))
                    {
                        error = "The exported file does not look like a DWG (header '" + signature + "'); it was discarded.";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "The exported DWG file could not be checked: " + ex.Message;
                return false;
            }
        }

        private static string SanitizeForTempFile(int index, string sheetNumber, string sheetName)
        {
            string number = NameRules.SanitizeFileName(string.IsNullOrEmpty(sheetNumber) ? "sheet" : sheetNumber);
            string name = NameRules.SanitizeFileName(string.IsNullOrEmpty(sheetName) ? number : sheetName);
            if (name.Length > 40) name = name.Substring(0, 40).TrimEnd('.', ' ', '-');
            return index.ToString("000") + "_" + number + "_" + name;
        }

        private static void DeleteIfInside(string path, string folder)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return;
                string fullPath = Path.GetFullPath(path);
                string fullFolder = Path.GetFullPath(folder);
                if (!fullFolder.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                {
                    fullFolder += Path.DirectorySeparatorChar;
                }
                if (fullPath.StartsWith(fullFolder, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("RevitDwgExporter: could not delete partial temp file: " + ex.Message);
            }
        }

        private static void SafeDispose(object disposable)
        {
            try
            {
                IDisposable d = disposable as IDisposable;
                if (d != null) d.Dispose();
            }
            catch { }
        }
    }
}
