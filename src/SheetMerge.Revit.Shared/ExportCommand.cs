using System;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>
    /// Ribbon command. TransactionMode.ReadOnly guarantees Revit itself prevents any model
    /// modification by this add-in; the export pipeline only reads the document and writes
    /// DWG/report files outside Revit. All work happens inside guarded blocks: this method
    /// never throws back into Revit.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                Log.Init(SettingsStore.LogDirectory);

                UIApplication uiApp = commandData == null ? null : commandData.Application;
                UIDocument uiDoc = uiApp == null ? null : uiApp.ActiveUIDocument;
                Document doc = uiDoc == null ? null : uiDoc.Document;
                if (doc == null)
                {
                    ShowFriendlyError("No Revit project is open.", "Open a project in Revit, then click SheetMerge again.");
                    return Result.Cancelled;
                }

                string versionNumber = SafeVersion(uiApp);
                string projectName = SafeProjectName(doc);
                string projectFileName = SafeProjectFileName(doc);

                int[] placeholderCount = new int[1];
                System.Collections.Generic.List<SheetSelectionInfo> sheets = RevitSheetReader.ReadSheets(doc, placeholderCount);
                System.Collections.Generic.List<string> setups = RevitDwgExporter.ListExportSetups(doc);

                AppSettings settings = SettingsStore.LoadSettings();
                System.Collections.Generic.List<ExportPreset> presets = SettingsStore.LoadPresets();

                string pluginDll = ResolvePluginDllPath(null);
                AutoCadInfo autoCad = null;
                try { autoCad = AutoCadLocator.Locate(settings.AutoCadConsolePath); } catch (Exception ex) { Log.Warn("ExportCommand: AutoCAD locate failed: " + ex.Message); }
                if (autoCad != null && autoCad.IsFound)
                {
                    pluginDll = ResolvePluginDllPath(autoCad);
                }

                MainWindowContext context = new MainWindowContext();
                context.Document = doc;
                context.ProjectName = projectName;
                context.ProjectFileName = projectFileName;
                context.RevitVersionLabel = "Revit " + versionNumber;
                context.RevitVersionNumber = versionNumber;
                context.Sheets = sheets;
                context.PlaceholderSheetCount = placeholderCount[0];
                context.ExportSetups = setups;
                context.AutoCad = autoCad;
                context.AutoCadPluginDllPath = pluginDll;
                context.Settings = settings;
                context.Presets = presets;

                if (sheets.Count == 0)
                {
                    ShowFriendlyError("This project has no sheets to export.",
                        "SheetMerge works with ViewSheet elements. Create or open sheets in Revit first." + (placeholderCount[0] > 0 ? " (" + placeholderCount[0] + " placeholder sheet(s) were ignored.)" : string.Empty));
                    return Result.Cancelled;
                }

                MainWindow window = new MainWindow(context);
                try
                {
                    System.Windows.Interop.WindowInteropHelper helper = new System.Windows.Interop.WindowInteropHelper(window);
                    helper.Owner = uiApp.MainWindowHandle;
                }
                catch (Exception ex)
                {
                    Log.Warn("ExportCommand: could not set window owner (non-fatal): " + ex.Message);
                }
                window.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                try { Log.Error("ExportCommand failed unexpectedly; Revit is unaffected.", ex); } catch { }
                try { ShowFriendlyError("SheetMerge could not start.", "An internal error was logged (see %APPDATA%\\SheetMerge\\logs). Your Revit model was not modified. Details: " + ex.Message); } catch { }
                return Result.Cancelled;
            }
        }

        private static string ResolvePluginDllPath(AutoCadInfo autoCad)
        {
            try
            {
                string flavor = autoCad == null ? "net8" : autoCad.PluginFlavorFolder;
                string dir = SheetMergeApp.GetAssemblyDirectory();
                return Path.Combine(dir, "AutoCAD", flavor, "SheetMerge.AutoCAD.dll");
            }
            catch { return string.Empty; }
        }

        private static string SafeVersion(UIApplication uiApp)
        {
            try { return uiApp == null ? string.Empty : (uiApp.Application == null ? string.Empty : (uiApp.Application.VersionNumber ?? string.Empty)); }
            catch { return string.Empty; }
        }

        private static string SafeProjectName(Document doc)
        {
            try
            {
                string path = doc.PathName;
                string name = string.IsNullOrEmpty(path) ? null : Path.GetFileNameWithoutExtension(path);
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch { }
            try { return string.IsNullOrEmpty(doc.Title) ? "Project" : doc.Title; } catch { return "Project"; }
        }

        private static string SafeProjectFileName(Document doc)
        {
            try
            {
                string path = doc.PathName;
                string name = string.IsNullOrEmpty(path) ? null : Path.GetFileName(path);
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch { }
            try { return string.IsNullOrEmpty(doc.Title) ? "(unsaved project)" : doc.Title; } catch { return "(unsaved project)"; }
        }

        private static void ShowFriendlyError(string title, string detail)
        {
            try
            {
                TaskDialog dialog = new TaskDialog("SheetMerge");
                dialog.MainInstruction = title;
                dialog.MainContent = detail;
                dialog.Show();
            }
            catch
            {
                try { Log.Error("SheetMerge: " + title + " — " + detail); } catch { }
            }
        }
    }
}
