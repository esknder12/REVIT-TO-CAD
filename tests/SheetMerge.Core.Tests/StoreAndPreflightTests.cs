using System;
using System.Collections.Generic;
using System.IO;
using SheetMerge.Core;
using Xunit;

namespace SheetMerge.Core.Tests
{
    public class StoreAndPreflightTests
    {
        [Fact]
        public void JsonStore_RoundTripsManifest()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SheetMergeTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                MergeManifest manifest = new MergeManifest();
                manifest.ProjectName = "Tower";
                manifest.OutputPath = Path.Combine(dir, "out.dwg");
                SheetManifestEntry entry = new SheetManifestEntry();
                entry.Index = 1;
                entry.SheetNumber = "A-101";
                entry.SheetName = "Ground Floor Plan";
                entry.LayoutName = "Ground Floor Plan";
                entry.ScaleFactor = 50;
                entry.Warnings.Add("note");
                manifest.Sheets.Add(entry);

                string path = Path.Combine(dir, "manifest.json");
                Assert.True(JsonStore.Save(path, manifest));
                MergeManifest loaded = JsonStore.Load<MergeManifest>(path, delegate { return null; });

                Assert.NotNull(loaded);
                Assert.Equal("Tower", loaded.ProjectName);
                Assert.Single(loaded.Sheets);
                Assert.Equal("A-101", loaded.Sheets[0].SheetNumber);
                Assert.Equal(50, loaded.Sheets[0].ScaleFactor);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void JsonStore_MissingFileReturnsFallback()
        {
            string path = Path.Combine(Path.GetTempPath(), "SheetMergeTests-" + Guid.NewGuid().ToString("N") + "-nope.json");
            AppSettings loaded = JsonStore.Load<AppSettings>(path, delegate { return new AppSettings(); });
            Assert.NotNull(loaded);
            Assert.Equal(DwgFileVersion.DWG2007, loaded.DefaultDwgVersion);
        }

        [Fact]
        public void BuiltInPresets_MatchSpecificationDefaults()
        {
            List<ExportPreset> presets = SettingsStore.BuiltInPresets();
            Assert.Equal(3, presets.Count);
            Assert.Equal(DwgFileVersion.DWG2007, presets[0].DwgVersion);
            Assert.Equal(DwgFileVersion.DWG2013, presets[1].DwgVersion);
            Assert.Equal(DwgFileVersion.DWG2018, presets[2].DwgVersion);
        }

        [Fact]
        public void Preflight_BlocksWhenNothingSelected()
        {
            PreflightContext ctx = new PreflightContext();
            ctx.TotalSheetsInProject = 5;
            ctx.SelectedSheets = new List<SheetSelectionInfo>();
            ctx.OutputFolder = Path.GetTempPath();
            List<PreflightIssue> issues = PreflightChecker.Check(ctx);
            Assert.Contains(issues, i => i.Code == "NothingSelected" && i.Severity == IssueSeverity.Error);
        }

        [Fact]
        public void Preflight_DetectsLockedOutputFile()
        {
            string path = Path.Combine(Path.GetTempPath(), "SheetMergeTests-" + Guid.NewGuid().ToString("N") + ".dwg");
            File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            try
            {
                using (FileStream locking = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.True(PreflightChecker.IsFileLocked(path));
                }
                Assert.False(PreflightChecker.IsFileLocked(path));
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }
    }
}
