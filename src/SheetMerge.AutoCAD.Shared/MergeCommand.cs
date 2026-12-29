using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using SheetMerge.Core;

namespace SheetMerge.AutoCAD.Shared
{
    /// <summary>
    /// Headless entry point invoked by accoreconsole.exe:
    ///   NETLOAD SheetMerge.AutoCAD.dll  /  SHEETMERGE_MERGE
    /// The manifest path arrives via the SHEETMERGE_MANIFEST environment variable
    /// (set both as a process env var and via AutoLISP setenv in the run script).
    /// This command NEVER shows a dialog and NEVER throws: it always writes
    /// merge-result.json next to the manifest so the Revit side can report accurately.
    /// </summary>
    public class MergeCommand
    {
        public const string CommandName = "SHEETMERGE_MERGE";
        public const string ManifestEnvVar = "SHEETMERGE_MANIFEST";

        [CommandMethod(CommandName)]
        public void Merge()
        {
            MergeResult result = new MergeResult();
            result.StartedUtc = DateTime.UtcNow;
            string manifestPath = null;

            try
            {
                Log.Init(SettingsStore.LogDirectory);
                manifestPath = ResolveManifestPath();
                result.AutoCadVersion = ReadAutoCadVersion();

                Document doc = Application.DocumentManager == null ? null : Application.DocumentManager.MdiActiveDocument;
                if (doc == null)
                {
                    result.Success = false;
                    result.Message = "No active drawing. accoreconsole.exe must be started with /i <host.dwg> so the merge has a host database.";
                    Log.Error("MergeCommand: " + result.Message);
                    return;
                }

                if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath))
                {
                    result.Success = false;
                    result.Message = "Merge manifest not found (SHEETMERGE_MANIFEST='" + (manifestPath ?? "(null)") + "').";
                    Log.Error("MergeCommand: " + result.Message);
                    return;
                }

                DwgMerger merger = new DwgMerger();
                merger.Run(doc, manifestPath, result);
            }
            catch (Exception ex)
            {
                try { Log.Error("MergeCommand: merge failed unexpectedly.", ex); } catch { }
                result.Success = false;
                result.Message = "Merge failed unexpectedly: " + ex.Message;
            }
            finally
            {
                result.FinishedUtc = DateTime.UtcNow;
                try
                {
                    if (!string.IsNullOrEmpty(manifestPath))
                    {
                        string resultPath = MergeRunnerPaths.ResultPathForManifest(manifestPath);
                        JsonStore.Save<MergeResult>(resultPath, result);
                    }
                }
                catch (Exception ex)
                {
                    try { Log.Error("MergeCommand: could not write merge-result.json.", ex); } catch { }
                }
                try
                {
                    Document doc = Application.DocumentManager == null ? null : Application.DocumentManager.MdiActiveDocument;
                    if (doc != null && doc.Editor != null)
                    {
                        doc.Editor.WriteMessage("\nSHEETMERGE_RESULT success=" + result.Success + " message=" + (result.Message ?? string.Empty) + "\n");
                    }
                }
                catch { }
            }
        }

        private static string ResolveManifestPath()
        {
            try
            {
                string value = null;
                try { value = Application.GetEnvironmentVariable(ManifestEnvVar); } catch { }
                if (string.IsNullOrWhiteSpace(value))
                {
                    value = Environment.GetEnvironmentVariable(ManifestEnvVar);
                }
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
            catch { return null; }
        }

        private static string ReadAutoCadVersion()
        {
            try
            {
                object product = Application.GetSystemVariable("PRODUCTNAME");
                object version = Application.GetSystemVariable("ACADVER");
                string text = (product == null ? string.Empty : product.ToString()) + " " + (version == null ? string.Empty : version.ToString());
                return text.Trim();
            }
            catch { return string.Empty; }
        }
    }

    /// <summary>Shared path helper (manifest -> result file), mirroring the Revit-side runner.</summary>
    public static class MergeRunnerPaths
    {
        public static string ResultPathForManifest(string manifestPath)
        {
            if (string.IsNullOrEmpty(manifestPath)) return "merge-result.json";
            string dir = Path.GetDirectoryName(manifestPath);
            return string.IsNullOrEmpty(dir) ? "merge-result.json" : Path.Combine(dir, "merge-result.json");
        }
    }
}
