using System;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>
    /// Add-in entry point. OnStartup never throws and always returns Succeeded: a broken
    /// SheetMerge must never prevent Revit from starting. Failures are logged to
    /// %APPDATA%\SheetMerge\logs instead of being shown as Revit errors during startup.
    /// </summary>
    public class SheetMergeApp : IExternalApplication
    {
        public const string TabName = "SheetMerge";
        public const string PanelName = "Export";
        public const string ButtonName = "SheetMergeExport";

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                Log.Init(SettingsStore.LogDirectory);
                Log.Info("SheetMergeApp.OnStartup (assembly " + SafeAssemblyVersion() + ")");

                AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs args)
                {
                    try { Log.Error("Unhandled AppDomain exception (IsTerminating=" + args.IsTerminating + "): " + (args.ExceptionObject == null ? "?" : args.ExceptionObject.ToString())); }
                    catch { }
                };

                CreateRibbon(application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                try { Log.Error("SheetMergeApp.OnStartup failed; Revit startup continues without the ribbon button.", ex); } catch { }
                return Result.Succeeded;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                Log.Info("SheetMergeApp.OnShutdown");
            }
            catch { }
            return Result.Succeeded;
        }

        private static void CreateRibbon(UIControlledApplication application)
        {
            if (application == null) return;

            try { application.CreateRibbonTab(TabName); }
            catch (Exception ex)
            {
                // Tab already exists (add-in reloaded) — that is fine.
                Log.Warn("SheetMergeApp: ribbon tab creation reported: " + ex.Message);
            }

            RibbonPanel panel = null;
            try
            {
                foreach (RibbonPanel existing in application.GetRibbonPanels(TabName))
                {
                    if (existing != null && string.Equals(existing.Name, PanelName, StringComparison.OrdinalIgnoreCase))
                    {
                        panel = existing;
                        break;
                    }
                }
            }
            catch { panel = null; }

            if (panel == null)
            {
                panel = application.CreateRibbonPanel(TabName, PanelName);
            }
            if (panel == null) return;

            // Avoid duplicate buttons if the add-in is reloaded.
            try
            {
                foreach (RibbonItem item in panel.GetItems())
                {
                    if (item != null && string.Equals(item.Name, ButtonName, StringComparison.Ordinal)) return;
                }
            }
            catch { }

            string assemblyPath = SafeAssemblyPath();
            PushButtonData buttonData = new PushButtonData(
                ButtonName,
                "SheetMerge",
                assemblyPath,
                typeof(ExportCommand).FullName);
            buttonData.ToolTip = "Export selected sheets from this Revit model into one merged DWG (Model Space tiles + named layouts).";
            buttonData.LongDescription = "Pick sheets, arrange them, preview the grid, then export a single DWG (2007 by default) with layers and colours unchanged from a normal Revit DWG export.";
            buttonData.SetContextualHelp(new ContextualHelp(ContextualHelpType.Url, "https://github.com/esknder12/REVIT-TO-CAD#readme"));

            BitmapImage large = LoadPackImage("icon32.png");
            if (large != null) buttonData.LargeImage = large;
            BitmapImage small = LoadPackImage("icon16.png");
            if (small != null) buttonData.Image = small;

            panel.AddItem(buttonData);
        }

        private static BitmapImage LoadPackImage(string fileName)
        {
            try
            {
                string assemblyName = Assembly.GetExecutingAssembly().GetName().Name;
                string uri = "pack://application:,,,/" + assemblyName + ";component/Resources/" + fileName;
                return new BitmapImage(new Uri(uri, UriKind.Absolute));
            }
            catch (Exception ex)
            {
                Log.Warn("SheetMergeApp: ribbon icon '" + fileName + "' could not be loaded (button will show text only): " + ex.Message);
                return null;
            }
        }

        private static string SafeAssemblyPath()
        {
            try
            {
                string location = Assembly.GetExecutingAssembly().Location;
                return string.IsNullOrEmpty(location) ? string.Empty : location;
            }
            catch { return string.Empty; }
        }

        private static string SafeAssemblyVersion()
        {
            try { return Assembly.GetExecutingAssembly().GetName().Version.ToString(); }
            catch { return "?"; }
        }

        internal static string GetAssemblyDirectory()
        {
            try
            {
                string location = Assembly.GetExecutingAssembly().Location;
                string dir = string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
                return string.IsNullOrEmpty(dir) ? AppDomain.CurrentDomain.BaseDirectory : dir;
            }
            catch { return AppDomain.CurrentDomain.BaseDirectory; }
        }
    }
}
