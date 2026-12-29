using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SheetMerge.Core
{
    /// <summary>Where sheet content ends up in the merged DWG.</summary>
    [DataContract]
    public enum OutputMode
    {
        [EnumMember] LayoutsOnly = 0,
        [EnumMember] ModelSpaceOnly = 1,
        [EnumMember] Both = 2
    }

    [DataContract]
    public enum ArrangementMode
    {
        [EnumMember] Row = 0,
        [EnumMember] Column = 1,
        [EnumMember] Grid = 2
    }

    [DataContract]
    public enum ScaleMode
    {
        /// <summary>Model geometry at true size (main viewport scale = 1:1).</summary>
        [EnumMember] RealSize = 0,
        /// <summary>Sheet content exactly as exported by Revit (paper size).</summary>
        [EnumMember] PaperSize = 1
    }

    [DataContract]
    public enum DwgFileVersion
    {
        [EnumMember] DWG2007 = 0,
        [EnumMember] DWG2010 = 1,
        [EnumMember] DWG2013 = 2,
        [EnumMember] DWG2018 = 3
    }

    public static class DwgVersionInfo
    {
        public static string DisplayName(DwgFileVersion version)
        {
            switch (version)
            {
                case DwgFileVersion.DWG2010: return "AutoCAD 2010 DWG";
                case DwgFileVersion.DWG2013: return "AutoCAD 2013 DWG";
                case DwgFileVersion.DWG2018: return "AutoCAD 2018 DWG";
                default: return "AutoCAD 2007 DWG (Default)";
            }
        }

        public static string ShortName(DwgFileVersion version)
        {
            switch (version)
            {
                case DwgFileVersion.DWG2010: return "DWG 2010";
                case DwgFileVersion.DWG2013: return "DWG 2013";
                case DwgFileVersion.DWG2018: return "DWG 2018";
                default: return "DWG 2007";
            }
        }

        /// <summary>Key understood by the AutoCAD merge plug-in (matches Autodesk.AutoCAD.DatabaseServices.DwgVersion members).</summary>
        public static string AutoCadMemberName(DwgFileVersion version)
        {
            switch (version)
            {
                case DwgFileVersion.DWG2010: return "Ac2010";
                case DwgFileVersion.DWG2013: return "Ac2013";
                case DwgFileVersion.DWG2018: return "Ac2018";
                default: return "Ac2007";
            }
        }

        public static DwgFileVersion Parse(string value, DwgFileVersion fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string v = value.Trim();
            if (v.Equals("DWG2010", StringComparison.OrdinalIgnoreCase) || v.Equals("Ac2010", StringComparison.OrdinalIgnoreCase) || v.IndexOf("2010", StringComparison.Ordinal) >= 0) return DwgFileVersion.DWG2010;
            if (v.Equals("DWG2013", StringComparison.OrdinalIgnoreCase) || v.Equals("Ac2013", StringComparison.OrdinalIgnoreCase) || v.IndexOf("2013", StringComparison.Ordinal) >= 0) return DwgFileVersion.DWG2013;
            if (v.Equals("DWG2018", StringComparison.OrdinalIgnoreCase) || v.Equals("Ac2018", StringComparison.OrdinalIgnoreCase) || v.IndexOf("2018", StringComparison.Ordinal) >= 0) return DwgFileVersion.DWG2018;
            if (v.Equals("DWG2007", StringComparison.OrdinalIgnoreCase) || v.Equals("Ac2007", StringComparison.OrdinalIgnoreCase) || v.IndexOf("2007", StringComparison.Ordinal) >= 0) return DwgFileVersion.DWG2007;
            return fallback;
        }
    }

    /// <summary>Plain-data description of one Revit sheet. Safe to use off the Revit UI thread.</summary>
    [DataContract]
    public class SheetSelectionInfo
    {
        [DataMember] public long ElementId { get; set; }
        [DataMember] public string SheetNumber { get; set; }
        [DataMember] public string SheetName { get; set; }
        [DataMember] public string DisciplineKey { get; set; }
        [DataMember] public string DisciplineLabel { get; set; }
        /// <summary>Estimated paper width of the title block in mm (0 = unknown, merger measures the DWG instead).</summary>
        [DataMember] public double PaperWidthMm { get; set; }
        [DataMember] public double PaperHeightMm { get; set; }
        [DataMember] public bool HasTitleBlock { get; set; }
        /// <summary>Scale denominator of the largest placed viewport (e.g. 50 for 1:50). 0 = unknown.</summary>
        [DataMember] public int MainViewportScale { get; set; }
        /// <summary>All distinct viewport scale denominators on the sheet.</summary>
        [DataMember] public List<int> ViewportScales { get; set; }

        public SheetSelectionInfo()
        {
            SheetNumber = string.Empty;
            SheetName = string.Empty;
            DisciplineKey = "Other";
            DisciplineLabel = "Other";
            ViewportScales = new List<int>();
        }
    }

    /// <summary>A saved set of output choices. Sheet numbers (not element ids) are stored so presets survive across projects.</summary>
    [DataContract]
    public class ExportPreset
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public OutputMode OutputMode { get; set; }
        [DataMember] public ArrangementMode Arrangement { get; set; }
        [DataMember] public ScaleMode ScaleMode { get; set; }
        [DataMember] public DwgFileVersion DwgVersion { get; set; }
        [DataMember] public double GapMm { get; set; }
        [DataMember] public bool GapIsAuto { get; set; }
        [DataMember] public int ItemsPerRow { get; set; }
        [DataMember] public string ExportSetupName { get; set; }
        [DataMember] public bool LayoutsUseSheetNumberPrefix { get; set; }
        [DataMember] public string FileNameTemplate { get; set; }
        [DataMember] public List<string> SheetNumbers { get; set; }
        [DataMember] public bool IsBuiltIn { get; set; }

        public ExportPreset()
        {
            Name = string.Empty;
            OutputMode = OutputMode.Both;
            Arrangement = ArrangementMode.Row;
            ScaleMode = ScaleMode.RealSize;
            DwgVersion = DwgFileVersion.DWG2007;
            GapMm = 250;
            GapIsAuto = false;
            ItemsPerRow = 4;
            ExportSetupName = string.Empty;
            LayoutsUseSheetNumberPrefix = false;
            FileNameTemplate = "{project}_{preset}_{date}";
            SheetNumbers = new List<string>();
        }

        public ExportPreset Clone()
        {
            ExportPreset copy = new ExportPreset();
            copy.Name = Name;
            copy.OutputMode = OutputMode;
            copy.Arrangement = Arrangement;
            copy.ScaleMode = ScaleMode;
            copy.DwgVersion = DwgVersion;
            copy.GapMm = GapMm;
            copy.GapIsAuto = GapIsAuto;
            copy.ItemsPerRow = ItemsPerRow;
            copy.ExportSetupName = ExportSetupName;
            copy.LayoutsUseSheetNumberPrefix = LayoutsUseSheetNumberPrefix;
            copy.FileNameTemplate = FileNameTemplate;
            copy.SheetNumbers = SheetNumbers == null ? new List<string>() : new List<string>(SheetNumbers);
            copy.IsBuiltIn = IsBuiltIn;
            return copy;
        }
    }

    [DataContract]
    public class AppSettings
    {
        [DataMember] public string LastFolder { get; set; }
        [DataMember] public string LastPresetName { get; set; }
        [DataMember] public string LastExportSetupName { get; set; }
        [DataMember] public string FileNameTemplate { get; set; }
        [DataMember] public DwgFileVersion DefaultDwgVersion { get; set; }
        [DataMember] public string AutoCadConsolePath { get; set; }
        [DataMember] public int MergeTimeoutMinutes { get; set; }
        [DataMember] public bool KeepTempFilesAlways { get; set; }
        [DataMember] public bool LayoutsUseSheetNumberPrefix { get; set; }
        [DataMember] public string LicenceKey { get; set; }
        [DataMember] public bool LicenceCheckEnabled { get; set; }
        [DataMember] public double WindowWidth { get; set; }
        [DataMember] public double WindowHeight { get; set; }

        public AppSettings()
        {
            LastFolder = string.Empty;
            LastPresetName = string.Empty;
            LastExportSetupName = string.Empty;
            FileNameTemplate = "{project}_{preset}_{date}";
            DefaultDwgVersion = DwgFileVersion.DWG2007;
            AutoCadConsolePath = string.Empty;
            MergeTimeoutMinutes = 20;
            KeepTempFilesAlways = false;
            LayoutsUseSheetNumberPrefix = false;
            LicenceKey = string.Empty;
            LicenceCheckEnabled = false;
            WindowWidth = 1200;
            WindowHeight = 760;
        }
    }

    /// <summary>One sheet's instructions for the AutoCAD merge plug-in.</summary>
    [DataContract]
    public class SheetManifestEntry
    {
        [DataMember] public int Index { get; set; }
        [DataMember] public long ElementId { get; set; }
        [DataMember] public string SheetNumber { get; set; }
        [DataMember] public string SheetName { get; set; }
        [DataMember] public string LayoutName { get; set; }
        [DataMember] public string SourceDwgPath { get; set; }
        /// <summary>Multiplier from exported (paper) mm to output mm. 1 = paper size, main viewport denominator = real size.</summary>
        [DataMember] public double ScaleFactor { get; set; }
        [DataMember] public int MainViewportScale { get; set; }
        [DataMember] public List<int> OtherViewportScales { get; set; }
        [DataMember] public double PaperWidthMm { get; set; }
        [DataMember] public double PaperHeightMm { get; set; }
        [DataMember] public bool IncludeLayout { get; set; }
        [DataMember] public bool IncludeModelSpace { get; set; }
        [DataMember] public List<string> Warnings { get; set; }

        public SheetManifestEntry()
        {
            SheetNumber = string.Empty;
            SheetName = string.Empty;
            LayoutName = string.Empty;
            SourceDwgPath = string.Empty;
            ScaleFactor = 1.0;
            OtherViewportScales = new List<int>();
            Warnings = new List<string>();
        }
    }

    /// <summary>The hand-off file between the Revit add-in and the headless AutoCAD merge plug-in.</summary>
    [DataContract]
    public class MergeManifest
    {
        [DataMember] public string SchemaVersion { get; set; }
        [DataMember] public string ProjectName { get; set; }
        [DataMember] public string OutputPath { get; set; }
        [DataMember] public string OutputDwgVersion { get; set; }
        [DataMember] public OutputMode OutputMode { get; set; }
        [DataMember] public ArrangementMode Arrangement { get; set; }
        [DataMember] public double GapMm { get; set; }
        [DataMember] public bool GapIsAuto { get; set; }
        [DataMember] public int ItemsPerRow { get; set; }
        [DataMember] public ScaleMode ScaleMode { get; set; }
        [DataMember] public string ExportSetupName { get; set; }
        [DataMember] public string HostDwgPath { get; set; }
        [DataMember] public DateTime CreatedUtc { get; set; }
        [DataMember] public List<SheetManifestEntry> Sheets { get; set; }

        public MergeManifest()
        {
            SchemaVersion = "1";
            ProjectName = string.Empty;
            OutputPath = string.Empty;
            OutputDwgVersion = "Ac2007";
            OutputMode = OutputMode.Both;
            Arrangement = ArrangementMode.Row;
            GapMm = 250;
            GapIsAuto = false;
            ItemsPerRow = 4;
            ScaleMode = ScaleMode.RealSize;
            ExportSetupName = string.Empty;
            HostDwgPath = string.Empty;
            Sheets = new List<SheetManifestEntry>();
        }
    }

    [DataContract]
    public class SheetMergeOutcome
    {
        [DataMember] public string SheetNumber { get; set; }
        [DataMember] public string LayoutName { get; set; }
        [DataMember] public bool Exported { get; set; }
        [DataMember] public bool Merged { get; set; }
        [DataMember] public bool LayoutCreated { get; set; }
        [DataMember] public double TileWidthMm { get; set; }
        [DataMember] public double TileHeightMm { get; set; }
        [DataMember] public double TileOriginX { get; set; }
        [DataMember] public double TileOriginY { get; set; }
        [DataMember] public int ModelObjects { get; set; }
        [DataMember] public string Error { get; set; }
        [DataMember] public List<string> Warnings { get; set; }
        [DataMember] public List<string> MissingFonts { get; set; }
        [DataMember] public List<string> MissingImages { get; set; }
        [DataMember] public List<string> CopiedImages { get; set; }

        public SheetMergeOutcome()
        {
            SheetNumber = string.Empty;
            LayoutName = string.Empty;
            Error = string.Empty;
            Warnings = new List<string>();
            MissingFonts = new List<string>();
            MissingImages = new List<string>();
            CopiedImages = new List<string>();
        }
    }

    /// <summary>Result written back by the AutoCAD merge plug-in.</summary>
    [DataContract]
    public class MergeResult
    {
        [DataMember] public bool Success { get; set; }
        [DataMember] public string Message { get; set; }
        [DataMember] public string AutoCadVersion { get; set; }
        [DataMember] public DateTime StartedUtc { get; set; }
        [DataMember] public DateTime FinishedUtc { get; set; }
        [DataMember] public long OutputFileSizeBytes { get; set; }
        [DataMember] public int LayoutCount { get; set; }
        [DataMember] public int AuditErrorCount { get; set; }
        [DataMember] public bool AuditPassed { get; set; }
        [DataMember] public bool LayerCheckPassed { get; set; }
        [DataMember] public List<string> FinalLayers { get; set; }
        [DataMember] public List<string> Warnings { get; set; }
        [DataMember] public List<SheetMergeOutcome> Sheets { get; set; }

        public MergeResult()
        {
            Message = string.Empty;
            AutoCadVersion = string.Empty;
            FinalLayers = new List<string>();
            Warnings = new List<string>();
            Sheets = new List<SheetMergeOutcome>();
        }
    }

    [DataContract]
    public enum IssueSeverity
    {
        [EnumMember] Info = 0,
        [EnumMember] Warning = 1,
        [EnumMember] Error = 2
    }

    [DataContract]
    public class PreflightIssue
    {
        [DataMember] public IssueSeverity Severity { get; set; }
        [DataMember] public string Code { get; set; }
        [DataMember] public string SheetNumber { get; set; }
        [DataMember] public string Title { get; set; }
        [DataMember] public string Detail { get; set; }
        [DataMember] public string Fix { get; set; }

        public PreflightIssue()
        {
            Code = string.Empty;
            SheetNumber = string.Empty;
            Title = string.Empty;
            Detail = string.Empty;
            Fix = string.Empty;
        }

        public static PreflightIssue Error(string code, string title, string detail, string fix)
        {
            return new PreflightIssue { Severity = IssueSeverity.Error, Code = code, Title = title, Detail = detail, Fix = fix };
        }

        public static PreflightIssue Warn(string code, string title, string detail, string fix)
        {
            return new PreflightIssue { Severity = IssueSeverity.Warning, Code = code, Title = title, Detail = detail, Fix = fix };
        }

        public static PreflightIssue WarnForSheet(string code, string sheetNumber, string title, string detail, string fix)
        {
            PreflightIssue issue = Warn(code, title, detail, fix);
            issue.SheetNumber = sheetNumber;
            return issue;
        }
    }

    /// <summary>Everything the HTML report needs. Built only from plain data (thread-safe).</summary>
    [DataContract]
    public class ExportReport
    {
        [DataMember] public DateTime CreatedUtc { get; set; }
        [DataMember] public string ProjectName { get; set; }
        [DataMember] public string RevitVersion { get; set; }
        [DataMember] public string ExportSetupName { get; set; }
        [DataMember] public string OutputPath { get; set; }
        [DataMember] public string DwgVersion { get; set; }
        [DataMember] public string OutputMode { get; set; }
        [DataMember] public string Arrangement { get; set; }
        [DataMember] public string ScaleMode { get; set; }
        [DataMember] public double GapMm { get; set; }
        [DataMember] public string AutoCadVersion { get; set; }
        [DataMember] public bool Merged { get; set; }
        [DataMember] public bool SeparateDwgsExported { get; set; }
        [DataMember] public bool LayerCheckPassed { get; set; }
        [DataMember] public bool AuditPassed { get; set; }
        [DataMember] public double ElapsedSeconds { get; set; }
        [DataMember] public string TempFolderKept { get; set; }
        [DataMember] public List<string> GeneralWarnings { get; set; }
        [DataMember] public List<SheetMergeOutcome> Sheets { get; set; }

        public ExportReport()
        {
            ProjectName = string.Empty;
            RevitVersion = string.Empty;
            ExportSetupName = string.Empty;
            OutputPath = string.Empty;
            DwgVersion = string.Empty;
            OutputMode = string.Empty;
            Arrangement = string.Empty;
            ScaleMode = string.Empty;
            AutoCadVersion = string.Empty;
            TempFolderKept = string.Empty;
            GeneralWarnings = new List<string>();
            Sheets = new List<SheetMergeOutcome>();
        }
    }
}
