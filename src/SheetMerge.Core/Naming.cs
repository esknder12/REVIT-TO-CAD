using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SheetMerge.Core
{
    /// <summary>
    /// Sheet-name and file-name rules. Sheet names stay as written in Revit; only characters
    /// AutoCAD forbids are replaced, and every replacement is reported to the user.
    /// </summary>
    public static class NameRules
    {
        // Characters AutoCAD forbids in layout names: < > / \ " : ; ? * | , =
        private static readonly char[] InvalidLayoutChars = new char[] { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', ',', '=' };
        private const int MaxLayoutNameLength = 255;

        public static string SanitizeLayoutName(string raw, out bool changed)
        {
            changed = false;
            string name = raw == null ? string.Empty : raw.Trim();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c < 32 || Array.IndexOf(InvalidLayoutChars, c) >= 0)
                {
                    sb.Append('-');
                    changed = true;
                }
                else
                {
                    sb.Append(c);
                }
            }
            string cleaned = CollapseSpaces(sb.ToString()).Trim();
            if (cleaned.Length == 0) cleaned = "Sheet";
            if (cleaned.Equals("Model", StringComparison.OrdinalIgnoreCase) ||
                cleaned.Equals("Layout", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned + " Sheet";
                changed = true;
            }
            if (cleaned.Length > MaxLayoutNameLength)
            {
                cleaned = cleaned.Substring(0, MaxLayoutNameLength).TrimEnd();
                changed = true;
            }
            if (!string.Equals(cleaned, raw, StringComparison.Ordinal)) changed = true;
            return cleaned;
        }

        /// <summary>Returns a name not already in <paramref name="used"/> (case-insensitive), adding " (2)", " (3)"... when needed.</summary>
        public static string MakeUniqueLayoutName(string desired, ISet<string> used)
        {
            if (used == null) return desired;
            string candidate = desired;
            int suffix = 2;
            while (ContainsIgnoreCase(used, candidate))
            {
                string tag = " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
                string baseName = desired;
                int maxBase = MaxLayoutNameLength - tag.Length;
                if (baseName.Length > maxBase) baseName = baseName.Substring(0, maxBase).TrimEnd();
                candidate = baseName + tag;
                suffix++;
                if (suffix > 9999) break;
            }
            used.Add(candidate);
            return candidate;
        }

        public static bool ContainsIgnoreCase(ISet<string> set, string value)
        {
            if (set == null || value == null) return false;
            foreach (string s in set)
            {
                if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public static string SanitizeFileName(string raw)
        {
            string name = raw == null ? string.Empty : raw.Trim();
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                sb.Append(c < 32 || Array.IndexOf(invalid, c) >= 0 ? '-' : c);
            }
            string cleaned = CollapseSpaces(sb.ToString()).Trim().TrimEnd('.', ' ');
            if (cleaned.Length == 0) cleaned = "SheetMerge";
            // Windows reserved device names.
            string upper = cleaned.ToUpperInvariant();
            string[] reserved = new string[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
            for (int i = 0; i < reserved.Length; i++)
            {
                if (upper.Equals(reserved[i], StringComparison.Ordinal)) { cleaned = cleaned + "_"; break; }
            }
            return cleaned;
        }

        /// <summary>
        /// File-name template tokens: {project} {preset} {date} (yyyy-MM-dd) {yyyy} {MM} {dd} {count} {sheets}.
        /// Anything else is kept literally; the result is sanitised as a file name (without extension).
        /// </summary>
        public static string ApplyFileNameTemplate(string template, string projectName, string presetName, DateTime whenUtc, int sheetCount)
        {
            string t = string.IsNullOrWhiteSpace(template) ? "{project}_{preset}_{date}" : template.Trim();
            t = t.Replace("{project}", SanitizeFileName(projectName));
            t = t.Replace("{preset}", SanitizeFileName(presetName));
            t = t.Replace("{date}", whenUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            t = t.Replace("{yyyy}", whenUtc.Year.ToString(CultureInfo.InvariantCulture));
            t = t.Replace("{MM}", whenUtc.Month.ToString("00", CultureInfo.InvariantCulture));
            t = t.Replace("{dd}", whenUtc.Day.ToString("00", CultureInfo.InvariantCulture));
            t = t.Replace("{count}", sheetCount.ToString(CultureInfo.InvariantCulture));
            t = t.Replace("{sheets}", sheetCount.ToString(CultureInfo.InvariantCulture));
            if (t.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 4);
            return SanitizeFileName(t);
        }

        /// <summary>
        /// Discipline group derived from the sheet number prefix (A-101 -> Architecture,
        /// S-101 -> Structure, M/E/P -> MEP, anything else -> Other).
        /// </summary>
        public static void DisciplineOf(string sheetNumber, out string key, out string label)
        {
            key = "Other";
            label = "Other";
            if (string.IsNullOrWhiteSpace(sheetNumber)) return;
            char c = char.ToUpperInvariant(sheetNumber.Trim()[0]);
            switch (c)
            {
                case 'A': key = "Architecture"; label = "Architecture (A)"; break;
                case 'S': key = "Structure"; label = "Structure (S)"; break;
                case 'M':
                case 'E':
                case 'P': key = "MEP"; label = "MEP (M / E / P)"; break;
                case 'C': key = "Civil"; label = "Civil (C)"; break;
                case 'L': key = "Landscape"; label = "Landscape (L)"; break;
                default: key = "Other"; label = "Other"; break;
            }
        }

        private static string CollapseSpaces(string value)
        {
            StringBuilder sb = new StringBuilder(value.Length);
            bool previousWasSpace = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == ' ' || c == '\t')
                {
                    if (!previousWasSpace) sb.Append(' ');
                    previousWasSpace = true;
                }
                else
                {
                    sb.Append(c);
                    previousWasSpace = false;
                }
            }
            return sb.ToString();
        }
    }
}
