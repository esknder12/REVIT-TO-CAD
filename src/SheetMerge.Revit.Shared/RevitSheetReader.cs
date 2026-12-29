using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>
    /// Reads sheet information from the active document. MUST be called on the Revit UI thread
    /// while the add-in command is executing. Every per-sheet read is individually guarded:
    /// one unreadable sheet never stops the others from being listed.
    /// </summary>
    public static class RevitSheetReader
    {
        public static List<SheetSelectionInfo> ReadSheets(Document doc, int[] outPlaceholderCount)
        {
            List<SheetSelectionInfo> sheets = new List<SheetSelectionInfo>();
            int placeholders = 0;
            if (doc == null)
            {
                if (outPlaceholderCount != null && outPlaceholderCount.Length > 0) outPlaceholderCount[0] = 0;
                return sheets;
            }

            try
            {
                FilteredElementCollector collector = new FilteredElementCollector(doc);
                ICollection<Element> elements = collector.OfClass(typeof(ViewSheet)).ToElements();
                foreach (Element element in elements)
                {
                    try
                    {
                        ViewSheet sheet = element as ViewSheet;
                        if (sheet == null) continue;
                        if (sheet.IsPlaceholder)
                        {
                            placeholders++;
                            continue;
                        }
                        sheets.Add(ReadSheet(doc, sheet));
                    }
                    catch (Exception ex)
                    {
                        Log.Error("RevitSheetReader: a sheet could not be read and was skipped safely.", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("RevitSheetReader: sheet collection failed.", ex);
            }

            sheets.Sort(delegate (SheetSelectionInfo a, SheetSelectionInfo b)
            {
                int byNumber = string.Compare(a.SheetNumber, b.SheetNumber, StringComparison.OrdinalIgnoreCase);
                if (byNumber != 0) return byNumber;
                return string.Compare(a.SheetName, b.SheetName, StringComparison.OrdinalIgnoreCase);
            });

            if (outPlaceholderCount != null && outPlaceholderCount.Length > 0) outPlaceholderCount[0] = placeholders;
            return sheets;
        }

        private static SheetSelectionInfo ReadSheet(Document doc, ViewSheet sheet)
        {
            SheetSelectionInfo info = new SheetSelectionInfo();
            info.ElementId = ElementIdHelper.ToInt64(sheet.Id);
            info.SheetNumber = SafeString(delegate { return sheet.SheetNumber; }, string.Empty);
            info.SheetName = SafeString(delegate { return sheet.Name; }, info.SheetNumber);
            string key, label;
            NameRules.DisciplineOf(info.SheetNumber, out key, out label);
            info.DisciplineKey = key;
            info.DisciplineLabel = label;

            try
            {
                ReadTitleBlockSize(doc, sheet, info);
            }
            catch (Exception ex)
            {
                Log.Warn("RevitSheetReader: title block size unavailable for sheet " + info.SheetNumber + ": " + ex.Message);
            }

            try
            {
                ReadViewportScales(doc, sheet, info);
            }
            catch (Exception ex)
            {
                Log.Warn("RevitSheetReader: viewport scales unavailable for sheet " + info.SheetNumber + ": " + ex.Message);
            }

            return info;
        }

        private static XYZ GetOutlinePoint(Outline outline, bool maximum)
        {
            if (outline == null) return null;
            string[] candidates = maximum
                ? new string[] { "MaxPoint", "Maximum", "Max" }
                : new string[] { "MinPoint", "Minimum", "Min" };
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    System.Reflection.PropertyInfo prop = outline.GetType().GetProperty(candidates[i]);
                    if (prop == null) continue;
                    XYZ value = prop.GetValue(outline, null) as XYZ;
                    if (value != null) return value;
                }
                catch { }
            }
            return null;
        }

        private static void ReadTitleBlockSize(Document doc, ViewSheet sheet, SheetSelectionInfo info)
        {
            Element titleBlock = TryGetTitleBlockElement(doc, sheet);
            if (titleBlock == null) return;

            BoundingBoxXYZ box = null;
            try { box = titleBlock.get_BoundingBox(sheet); } catch { box = null; }
            if (box == null) return;

            // Sheet space: 1 internal foot unit equals 1 inch on paper, so mm = feet * 12 * 25.4.
            // This is an estimate for the preview and warnings only; the merger measures the
            // actual DWG extents, so an estimate error here can never corrupt the output.
            double widthMm = Math.Abs(box.Max.X - box.Min.X) * 304.8;
            double heightMm = Math.Abs(box.Max.Y - box.Min.Y) * 304.8;
            if (widthMm > 1 && heightMm > 1)
            {
                info.PaperWidthMm = widthMm;
                info.PaperHeightMm = heightMm;
                info.HasTitleBlock = true;
            }
        }

        private static Element TryGetTitleBlockElement(Document doc, ViewSheet sheet)
        {
            // Preferred: ViewSheet.GetTitleBlockElement() (Revit 2021+). Invoked by name so
            // this compiles identically against every Revit version.
            try
            {
                System.Reflection.MethodInfo method = sheet.GetType().GetMethod("GetTitleBlockElement", Type.EmptyTypes);
                if (method != null)
                {
                    object result = method.Invoke(sheet, null);
                    Element el = result as Element;
                    if (el != null) return el;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("RevitSheetReader: GetTitleBlockElement failed: " + ex.Message);
            }

            // Fallback: title block family instances that live on the sheet.
            try
            {
                FilteredElementCollector collector = new FilteredElementCollector(doc, sheet.Id);
                ICollection<Element> found = collector.OfCategory(BuiltInCategory.OST_TitleBlocks).ToElements();
                foreach (Element el in found)
                {
                    if (el != null) return el;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("RevitSheetReader: title block fallback lookup failed: " + ex.Message);
            }
            return null;
        }

        private static void ReadViewportScales(Document doc, ViewSheet sheet, SheetSelectionInfo info)
        {
            List<int> scales = new List<int>();
            int mainScale = 0;
            double mainArea = -1;

            try
            {
                ICollection<ElementId> viewportIds = sheet.GetAllViewports();
                if (viewportIds != null)
                {
                    foreach (ElementId viewportId in viewportIds)
                    {
                        try
                        {
                            Viewport viewport = doc.GetElement(viewportId) as Viewport;
                            if (viewport == null) continue;
                            View view = doc.GetElement(viewport.ViewId) as View;
                            if (view == null) continue;
                            int scale = view.Scale;
                            if (scale > 0 && !scales.Contains(scale)) scales.Add(scale);

                            double area = 0;
                            try
                            {
                                Outline outline = viewport.GetBoxOutline();
                                XYZ outlineMin = GetOutlinePoint(outline, false);
                                XYZ outlineMax = GetOutlinePoint(outline, true);
                                if (outlineMin != null && outlineMax != null)
                                {
                                    double dx = Math.Abs(outlineMax.X - outlineMin.X);
                                    double dy = Math.Abs(outlineMax.Y - outlineMin.Y);
                                    area = dx * dy;
                                }
                            }
                            catch { area = 0; }

                            if (area >= mainArea)
                            {
                                mainArea = area;
                                mainScale = scale;
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("RevitSheetReader: one viewport could not be read: " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("RevitSheetReader: GetAllViewports failed: " + ex.Message);
            }

            // Fallback: if there are placed views but no viewport sizes, use the first view's scale.
            if (mainScale <= 0 && scales.Count > 0) mainScale = scales[0];

            scales.Sort();
            info.ViewportScales = scales;
            info.MainViewportScale = mainScale;
        }

        private static string SafeString(Func<string> getter, string fallback)
        {
            try
            {
                string value = getter();
                return value ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }
    }
}
