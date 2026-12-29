using System;
using System.Collections.Generic;
using System.IO;

namespace SheetMerge.Core
{
    /// <summary>
    /// Locations and persistence for user settings and presets.
    /// Stored under %APPDATA%\SheetMerge so they are per-user, survive add-in updates and
    /// never require administrator rights.
    /// </summary>
    public static class SettingsStore
    {
        public const string AppFolderName = "SheetMerge";

        public static string RootDirectory
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData)) appData = Path.GetTempPath();
                return Path.Combine(appData, AppFolderName);
            }
        }

        public static string LogDirectory { get { return Path.Combine(RootDirectory, "logs"); } }
        public static string SettingsPath { get { return Path.Combine(RootDirectory, "settings.json"); } }
        public static string PresetsPath { get { return Path.Combine(RootDirectory, "presets.json"); } }

        public static AppSettings LoadSettings()
        {
            AppSettings settings = JsonStore.Load<AppSettings>(SettingsPath, delegate { return new AppSettings(); });
            if (settings == null) settings = new AppSettings();
            if (settings.MergeTimeoutMinutes < 1) settings.MergeTimeoutMinutes = 20;
            if (settings.MergeTimeoutMinutes > 240) settings.MergeTimeoutMinutes = 240;
            if (string.IsNullOrWhiteSpace(settings.FileNameTemplate)) settings.FileNameTemplate = "{project}_{preset}_{date}";
            return settings;
        }

        public static bool SaveSettings(AppSettings settings)
        {
            if (settings == null) return false;
            return JsonStore.Save<AppSettings>(SettingsPath, settings);
        }

        public static List<ExportPreset> LoadPresets()
        {
            List<ExportPreset> presets = JsonStore.Load<List<ExportPreset>>(PresetsPath, delegate { return null; });
            if (presets == null || presets.Count == 0 || !HasBuiltIns(presets))
            {
                presets = MergeBuiltIns(presets);
                JsonStore.Save<List<ExportPreset>>(PresetsPath, presets);
            }
            return presets;
        }

        public static bool SavePresets(List<ExportPreset> presets)
        {
            return JsonStore.Save<List<ExportPreset>>(PresetsPath, presets);
        }

        public static bool UpsertPreset(List<ExportPreset> presets, ExportPreset preset)
        {
            if (presets == null || preset == null || string.IsNullOrWhiteSpace(preset.Name)) return false;
            for (int i = 0; i < presets.Count; i++)
            {
                if (string.Equals(presets[i].Name, preset.Name, StringComparison.OrdinalIgnoreCase))
                {
                    preset.IsBuiltIn = presets[i].IsBuiltIn;
                    presets[i] = preset;
                    return SavePresets(presets);
                }
            }
            presets.Add(preset);
            return SavePresets(presets);
        }

        private static bool HasBuiltIns(List<ExportPreset> presets)
        {
            for (int i = 0; i < presets.Count; i++)
            {
                if (presets[i] != null && presets[i].IsBuiltIn) return true;
            }
            return false;
        }

        private static List<ExportPreset> MergeBuiltIns(List<ExportPreset> existing)
        {
            List<ExportPreset> result = existing ?? new List<ExportPreset>();
            List<ExportPreset> builtIns = BuiltInPresets();
            for (int i = 0; i < builtIns.Count; i++)
            {
                bool present = false;
                for (int j = 0; j < result.Count; j++)
                {
                    if (result[j] != null && string.Equals(result[j].Name, builtIns[i].Name, StringComparison.OrdinalIgnoreCase))
                    {
                        present = true;
                        break;
                    }
                }
                if (!present) result.Insert(i, builtIns[i]);
            }
            return result;
        }

        /// <summary>Factory presets from the product specification.</summary>
        public static List<ExportPreset> BuiltInPresets()
        {
            List<ExportPreset> list = new List<ExportPreset>();

            ExportPreset tender = new ExportPreset();
            tender.Name = "IFC Tender Set";
            tender.IsBuiltIn = true;
            tender.OutputMode = OutputMode.Both;
            tender.Arrangement = ArrangementMode.Row;
            tender.ScaleMode = ScaleMode.RealSize;
            tender.DwgVersion = DwgFileVersion.DWG2007;
            tender.GapMm = 250;
            tender.GapIsAuto = false;
            tender.ItemsPerRow = 4;
            tender.FileNameTemplate = "{project}_{preset}_{date}";
            list.Add(tender);

            ExportPreset client = new ExportPreset();
            client.Name = "Client Review";
            client.IsBuiltIn = true;
            client.OutputMode = OutputMode.Both;
            client.Arrangement = ArrangementMode.Grid;
            client.ScaleMode = ScaleMode.PaperSize;
            client.DwgVersion = DwgFileVersion.DWG2013;
            client.GapMm = 250;
            client.GapIsAuto = false;
            client.ItemsPerRow = 3;
            client.FileNameTemplate = "{project}_{preset}_{date}";
            list.Add(client);

            ExportPreset coordination = new ExportPreset();
            coordination.Name = "Internal Coordination";
            coordination.IsBuiltIn = true;
            coordination.OutputMode = OutputMode.ModelSpaceOnly;
            coordination.Arrangement = ArrangementMode.Grid;
            coordination.ScaleMode = ScaleMode.RealSize;
            coordination.DwgVersion = DwgFileVersion.DWG2018;
            coordination.GapMm = 0;
            coordination.GapIsAuto = true;
            coordination.ItemsPerRow = 4;
            coordination.FileNameTemplate = "{project}_{preset}_{date}";
            list.Add(coordination);

            return list;
        }
    }
}
