using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>A located AutoCAD installation able to run the headless merge plug-in.</summary>
    public class AutoCadInfo
    {
        public string ConsolePath;
        public string VersionLabel;
        public int Year;

        public bool IsFound
        {
            get { return !string.IsNullOrEmpty(ConsolePath) && File.Exists(ConsolePath); }
        }

        /// <summary>
        /// Full AutoCAD supports .NET plug-ins; AutoCAD LT cannot run this merge plug-in.
        /// The folder/product name must therefore not be an LT flavour.
        /// </summary>
        public bool IsFullAutoCad
        {
            get
            {
                string label = (VersionLabel ?? string.Empty) + " " + (ConsolePath ?? string.Empty);
                return label.IndexOf("LT", StringComparison.OrdinalIgnoreCase) < 0;
            }
        }

        /// <summary>Merge plug-in flavour folder: net8 for AutoCAD 2025+, net48 for 2023-2024.</summary>
        public string PluginFlavorFolder
        {
            get { return Year >= 2025 ? "net8" : "net48"; }
        }
    }

    /// <summary>
    /// Finds accoreconsole.exe without ever writing to the registry:
    /// 1) the user's override from Settings, 2) standard install folders 2023-2026,
    /// 3) the Autodesk uninstall/install registry keys (read-only).
    /// </summary>
    public static class AutoCadLocator
    {
        public static AutoCadInfo Locate(string userOverridePath)
        {
            try
            {
                AutoCadInfo fromOverride = FromExplicitPath(userOverridePath);
                if (fromOverride != null && fromOverride.IsFound) return fromOverride;
            }
            catch (Exception ex) { Log.Warn("AutoCadLocator: override check failed: " + ex.Message); }

            List<AutoCadInfo> candidates = new List<AutoCadInfo>();

            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            int[] years = new int[] { 2027, 2026, 2025, 2024, 2023 };
            for (int r = 0; r < roots.Length; r++)
            {
                if (string.IsNullOrEmpty(roots[r])) continue;
                for (int y = 0; y < years.Length; y++)
                {
                    string path = Path.Combine(roots[r], "Autodesk", "AutoCAD " + years[y], "accoreconsole.exe");
                    AutoCadInfo info = FromExplicitPath(path);
                    if (info != null) candidates.Add(info);
                }
            }

            try { AddRegistryCandidates(candidates); }
            catch (Exception ex) { Log.Warn("AutoCadLocator: registry scan failed (non-fatal): " + ex.Message); }

            AutoCadInfo best = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i] == null || !candidates[i].IsFound || !candidates[i].IsFullAutoCad) continue;
                if (candidates[i].Year < 2023) continue;
                if (best == null || candidates[i].Year > best.Year) best = candidates[i];
            }
            return best;
        }

        public static string DescribeNotFound()
        {
            return "No AutoCAD 2023 or later (full version) was found on this computer. SheetMerge can still export one DWG per sheet without merging.";
        }

        private static AutoCadInfo FromExplicitPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string trimmed = path.Trim().Trim('"');
            if (!File.Exists(trimmed)) return null;
            if (!string.Equals(Path.GetFileName(trimmed), "accoreconsole.exe", StringComparison.OrdinalIgnoreCase)) return null;

            AutoCadInfo info = new AutoCadInfo();
            info.ConsolePath = Path.GetFullPath(trimmed);
            string folder = Path.GetDirectoryName(info.ConsolePath) ?? string.Empty;
            info.VersionLabel = Path.GetFileName(folder);
            info.Year = ParseYear(info.VersionLabel);
            if (info.Year <= 0)
            {
                try
                {
                    System.Diagnostics.FileVersionInfo version = System.Diagnostics.FileVersionInfo.GetVersionInfo(info.ConsolePath);
                    string product = version == null ? null : version.ProductName;
                    if (!string.IsNullOrEmpty(product))
                    {
                        info.VersionLabel = product;
                        info.Year = ParseYear(product);
                    }
                }
                catch { }
            }
            return info;
        }

        private static int ParseYear(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            for (int i = 0; i + 4 <= text.Length; i++)
            {
                string digits = text.Substring(i, 4);
                int year;
                if (int.TryParse(digits, out year) && year >= 2000 && year <= 2100) return year;
            }
            return 0;
        }

        private static void AddRegistryCandidates(List<AutoCadInfo> candidates)
        {
            string[] hiveRoots = new string[]
            {
                @"SOFTWARE\Autodesk\AutoCAD",
                @"SOFTWARE\WOW6432Node\Autodesk\AutoCAD"
            };
            for (int h = 0; h < hiveRoots.Length; h++)
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(hiveRoots[h]))
                {
                    if (root == null) continue;
                    foreach (string versionName in root.GetSubKeyNames())
                    {
                        using (RegistryKey versionKey = root.OpenSubKey(versionName))
                        {
                            if (versionKey == null) continue;
                            foreach (string productName in versionKey.GetSubKeyNames())
                            {
                                using (RegistryKey productKey = versionKey.OpenSubKey(productName))
                                {
                                    if (productKey == null) continue;
                                    object location = productKey.GetValue("Location");
                                    string dir = location == null ? null : location.ToString();
                                    if (string.IsNullOrEmpty(dir)) continue;
                                    string[] probes = new string[]
                                    {
                                        Path.Combine(dir, "accoreconsole.exe"),
                                        Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\')) ?? dir, "accoreconsole.exe")
                                    };
                                    for (int p = 0; p < probes.Length; p++)
                                    {
                                        AutoCadInfo info = FromExplicitPath(probes[p]);
                                        if (info != null) candidates.Add(info);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
