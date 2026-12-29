using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SheetMerge.Core
{
    /// <summary>Writes the self-contained HTML check report (status per sheet, warnings, elapsed time).</summary>
    public static class ReportWriter
    {
        public static string BuildHtml(ExportReport report)
        {
            if (report == null) report = new ExportReport();
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"/>");
            sb.Append("<title>SheetMerge export report</title>");
            sb.Append("<style>");
            sb.Append("body{font-family:'Segoe UI',Inter,Arial,sans-serif;background:#F5F6F8;color:#1F2933;margin:24px}");
            sb.Append("h1{font-size:20px} h2{font-size:15px;margin-top:28px}");
            sb.Append(".card{background:#fff;border:1px solid #D9DDE3;border-radius:10px;padding:16px 20px;margin-bottom:16px}");
            sb.Append("table{border-collapse:collapse;width:100%} th,td{border-bottom:1px solid #E4E7EC;padding:6px 8px;text-align:left;font-size:13px;vertical-align:top}");
            sb.Append("th{color:#616E7C;font-weight:600} .ok{color:#1E8E5A;font-weight:600} .bad{color:#C53030;font-weight:600} .warn{color:#B7791F;font-weight:600}");
            sb.Append("code{font-family:Consolas,'Spline Sans Mono',monospace;font-size:12px} ul{margin:4px 0;padding-left:18px;font-size:12px}");
            sb.Append(".muted{color:#616E7C;font-size:12px}");
            sb.Append("</style></head><body>");
            sb.Append("<h1>SheetMerge export report</h1>");

            sb.Append("<div class=\"card\"><table>");
            Row(sb, "Project", report.ProjectName);
            Row(sb, "Created (UTC)", report.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            Row(sb, "Revit version", report.RevitVersion);
            Row(sb, "Revit DWG export setup", string.IsNullOrEmpty(report.ExportSetupName) ? "(Revit defaults)" : report.ExportSetupName);
            Row(sb, "Output file", report.OutputPath);
            Row(sb, "DWG version", report.DwgVersion);
            Row(sb, "Output mode", report.OutputMode);
            Row(sb, "Arrangement", report.Arrangement);
            Row(sb, "Gap", report.GapMm.ToString("0.###", CultureInfo.InvariantCulture) + " mm");
            Row(sb, "Scale mode", report.ScaleMode);
            Row(sb, "AutoCAD version", string.IsNullOrEmpty(report.AutoCadVersion) ? "(merge not run)" : report.AutoCadVersion);
            Row(sb, "Elapsed time", report.ElapsedSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            sb.Append("</table></div>");

            sb.Append("<div class=\"card\"><h2 style=\"margin-top:0\">Checks</h2><table>");
            CheckRow(sb, "Merged into one DWG", report.Merged);
            CheckRow(sb, "Separate DWGs exported", report.SeparateDwgsExported);
            CheckRow(sb, "Layers match the Revit export (no layers added)", report.LayerCheckPassed);
            CheckRow(sb, "AutoCAD audit passed", report.AuditPassed);
            sb.Append("</table>");
            if (!string.IsNullOrEmpty(report.TempFolderKept))
            {
                sb.Append("<p class=\"muted\">Temporary files kept at <code>").Append(Escape(report.TempFolderKept)).Append("</code></p>");
            }
            sb.Append("</div>");

            if (report.GeneralWarnings != null && report.GeneralWarnings.Count > 0)
            {
                sb.Append("<div class=\"card\"><h2 style=\"margin-top:0\">Warnings</h2><ul>");
                for (int i = 0; i < report.GeneralWarnings.Count; i++)
                {
                    sb.Append("<li>").Append(Escape(report.GeneralWarnings[i])).Append("</li>");
                }
                sb.Append("</ul></div>");
            }

            sb.Append("<div class=\"card\"><h2 style=\"margin-top:0\">Sheets</h2><table>");
            sb.Append("<tr><th>Sheet</th><th>Layout name</th><th>Status</th><th>Tile (mm)</th><th>Notes</th></tr>");
            if (report.Sheets != null)
            {
                for (int i = 0; i < report.Sheets.Count; i++)
                {
                    SheetMergeOutcome s = report.Sheets[i];
                    if (s == null) continue;
                    sb.Append("<tr><td><strong>").Append(Escape(s.SheetNumber)).Append("</strong><br/><span class=\"muted\">").Append(Escape(s.LayoutName)).Append("</span></td>");
                    sb.Append("<td><code>").Append(Escape(s.LayoutName)).Append("</code></td>");
                    if (!string.IsNullOrEmpty(s.Error))
                    {
                        sb.Append("<td class=\"bad\">Failed</td>");
                    }
                    else if (s.Merged || s.Exported)
                    {
                        sb.Append("<td class=\"ok\">").Append(s.Merged ? "Merged" : "Exported").Append("</td>");
                    }
                    else
                    {
                        sb.Append("<td class=\"warn\">Skipped</td>");
                    }
                    if (s.TileWidthMm > 0 || s.TileHeightMm > 0)
                    {
                        sb.Append("<td>").Append(Num(s.TileWidthMm)).Append(" × ").Append(Num(s.TileHeightMm)).Append("<br/><span class=\"muted\">@ ").Append(Num(s.TileOriginX)).Append(", ").Append(Num(s.TileOriginY)).Append("</span></td>");
                    }
                    else
                    {
                        sb.Append("<td>—</td>");
                    }
                    sb.Append("<td>");
                    if (!string.IsNullOrEmpty(s.Error)) sb.Append("<div class=\"bad\">").Append(Escape(s.Error)).Append("</div>");
                    AppendList(sb, s.Warnings);
                    AppendList(sb, PrefixAll(s.MissingFonts, "Missing font: "));
                    AppendList(sb, PrefixAll(s.MissingImages, "Missing image: "));
                    AppendList(sb, PrefixAll(s.CopiedImages, "Image copied beside DWG: "));
                    sb.Append("</td></tr>");
                }
            }
            sb.Append("</table></div>");
            sb.Append("<p class=\"muted\">SheetMerge adds no labels, frames or layers of its own. Layer names, colours, linetypes and lineweights come from the Revit DWG export unchanged.</p>");
            sb.Append("</body></html>");
            return sb.ToString();
        }

        public static bool WriteReport(ExportReport report, string htmlPath)
        {
            try
            {
                if (string.IsNullOrEmpty(htmlPath)) return false;
                string dir = Path.GetDirectoryName(htmlPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(htmlPath, BuildHtml(report), Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("ReportWriter: failed to write report '" + htmlPath + "'.", ex);
                return false;
            }
        }

        public static string BuildSummaryText(ExportReport report)
        {
            if (report == null) return "SheetMerge: no report data.";
            int ok = 0, failed = 0;
            if (report.Sheets != null)
            {
                for (int i = 0; i < report.Sheets.Count; i++)
                {
                    if (report.Sheets[i] == null) continue;
                    if (!string.IsNullOrEmpty(report.Sheets[i].Error)) failed++;
                    else if (report.Sheets[i].Merged || report.Sheets[i].Exported) ok++;
                }
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("SheetMerge finished ").Append(ok).Append(" of ").Append(ok + failed).Append(" sheets");
            if (failed > 0) sb.Append(" (").Append(failed).Append(" failed)");
            sb.Append(" in ").Append(report.ElapsedSeconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(" s.");
            if (report.Merged) sb.Append(" Merged DWG: ").Append(report.OutputPath);
            else if (report.SeparateDwgsExported) sb.Append(" Separate DWGs were exported instead of one merged file.");
            return sb.ToString();
        }

        private static void Row(StringBuilder sb, string label, string value)
        {
            sb.Append("<tr><th style=\"width:220px\">").Append(Escape(label)).Append("</th><td>").Append(Escape(value)).Append("</td></tr>");
        }

        private static void CheckRow(StringBuilder sb, string label, bool passed)
        {
            sb.Append("<tr><th>").Append(Escape(label)).Append("</th><td class=\"").Append(passed ? "ok" : "warn").Append("\">").Append(passed ? "Yes" : "No").Append("</td></tr>");
        }

        private static void AppendList(StringBuilder sb, List<string> items)
        {
            if (items == null || items.Count == 0) return;
            sb.Append("<ul>");
            for (int i = 0; i < items.Count; i++) sb.Append("<li>").Append(Escape(items[i])).Append("</li>");
            sb.Append("</ul>");
        }

        private static List<string> PrefixAll(List<string> items, string prefix)
        {
            List<string> result = new List<string>();
            if (items == null) return result;
            for (int i = 0; i < items.Count; i++) result.Add(prefix + items[i]);
            return result;
        }

        private static string Num(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
