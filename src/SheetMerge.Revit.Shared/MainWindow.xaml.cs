using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>Everything the main window needs from the Revit host, gathered on the UI thread before the window opens.</summary>
    public class MainWindowContext
    {
        public Document Document;
        public string ProjectName;
        public string ProjectFileName;
        public string RevitVersionLabel;
        public string RevitVersionNumber;
        public List<SheetSelectionInfo> Sheets;
        public int PlaceholderSheetCount;
        public List<string> ExportSetups;
        public AutoCadInfo AutoCad;
        public string AutoCadPluginDllPath;
        public AppSettings Settings;
        public List<ExportPreset> Presets;
    }

    /// <summary>
    /// Main SheetMerge window (modal). All Revit API work happens here on the UI thread;
    /// the AutoCAD merge runs in a child process. Every handler is guarded so an unexpected
    /// error shows a friendly message and is logged — it can never propagate into Revit.
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly MainWindowContext _context;
        private readonly MainViewModel _vm;
        private CancellationTokenSource _runCancellation;
        private DispatcherTimer _elapsedTimer;
        private Stopwatch _runStopwatch;
        private ExportRunRequest _lastRequest;
        private ExportRunResult _lastResult;
        private System.Windows.Point _dragStartPoint;
        private SheetRowViewModel _dragItem;
        private int _lastClickedSheetIndex = -1;
        private bool _suppressSelectAll;

        public MainWindow(MainWindowContext context)
        {
            _context = context;
            InitializeComponent();

            _vm = new MainViewModel();
            _vm.ProjectFileName = context.ProjectFileName;
            _vm.RevitVersionLabel = context.RevitVersionLabel;
            _vm.PlaceholderSheetCount = context.PlaceholderSheetCount;
            _vm.SheetInfos = context.Sheets;

            // Sensible first-open selection (the spec's example project has 32 sheets):
            // everything when the project is small; architecture sheets when it is large.
            bool anyArchitecture = false;
            for (int i = 0; i < context.Sheets.Count; i++)
            {
                if (string.Equals(context.Sheets[i].DisciplineKey, "Architecture", StringComparison.OrdinalIgnoreCase)) { anyArchitecture = true; break; }
            }
            bool selectArchitectureOnly = context.Sheets.Count > 20 && anyArchitecture;
            for (int i = 0; i < context.Sheets.Count; i++)
            {
                SheetSelectionInfo info = context.Sheets[i];
                SheetRowViewModel row = new SheetRowViewModel();
                row.ElementId = info.ElementId;
                row.SheetNumber = info.SheetNumber;
                row.SheetName = info.SheetName;
                row.DisciplineKey = info.DisciplineKey;
                row.IsChecked = selectArchitectureOnly
                    ? string.Equals(info.DisciplineKey, "Architecture", StringComparison.OrdinalIgnoreCase)
                    : true;
                row.CheckedChanged += delegate (SheetRowViewModel changed) { _vm.NotifySelectionChanged(); };
                _vm.AllSheets.Add(row);
            }

            if (context.Presets != null)
            {
                for (int i = 0; i < context.Presets.Count; i++) _vm.Presets.Add(context.Presets[i]);
            }
            _vm.ExportSetups.Add(MainViewModel.NoExportSetupLabel);
            if (context.ExportSetups != null)
            {
                for (int i = 0; i < context.ExportSetups.Count; i++) _vm.ExportSetups.Add(context.ExportSetups[i]);
            }

            AppSettings settings = context.Settings ?? new AppSettings();
            _vm.Folder = string.IsNullOrWhiteSpace(settings.LastFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))
                : settings.LastFolder;
            _vm.FileName = string.IsNullOrWhiteSpace(settings.FileNameTemplate) ? "{project}_{preset}_{date}" : settings.FileNameTemplate;
            _vm.LayoutsUseSheetNumberPrefix = settings.LayoutsUseSheetNumberPrefix;
            _vm.DwgVersion = settings.DefaultDwgVersion;
            if (!string.IsNullOrEmpty(settings.LastExportSetupName) && _vm.ExportSetups.Contains(settings.LastExportSetupName))
            {
                _vm.ExportSetupDisplay = settings.LastExportSetupName;
            }
            if (context.AutoCad != null && context.AutoCad.IsFound && context.AutoCad.IsFullAutoCad)
            {
                _vm.AutoCadFound = true;
                _vm.AutoCadLabel = "Detected: " + context.AutoCad.VersionLabel + " (" + context.AutoCad.ConsolePath + ")";
            }
            else
            {
                _vm.AutoCadFound = false;
                _vm.AutoCadLabel = AutoCadLocator.DescribeNotFound();
            }

            DataContext = _vm;
            _vm.PreviewChanged += delegate { try { PreviewCanvas.InvalidateVisual(); } catch { } };

            ExportPreset initialPreset = FindPreset(settings.LastPresetName);
            if (initialPreset == null && _vm.Presets.Count > 0) initialPreset = _vm.Presets[0];
            if (initialPreset != null)
            {
                // Apply values but keep the sensible default selection on first open.
                bool[] selectionBackup = new bool[_vm.AllSheets.Count];
                for (int i = 0; i < _vm.AllSheets.Count; i++) selectionBackup[i] = _vm.AllSheets[i].IsChecked;
                _vm.SetSelectedPresetQuietly(initialPreset);
                if (initialPreset.SheetNumbers != null && initialPreset.SheetNumbers.Count == 0)
                {
                    for (int i = 0; i < _vm.AllSheets.Count; i++) _vm.AllSheets[i].IsChecked = selectionBackup[i];
                    _vm.NotifySelectionChanged();
                }
            }

            _vm.NotifySelectionChanged();
            _vm.RefreshPreview();

            double w = settings.WindowWidth;
            double h = settings.WindowHeight;
            if (w >= MinWidth) Width = w;
            if (h >= MinHeight) Height = h;

            _elapsedTimer = new DispatcherTimer();
            _elapsedTimer.Interval = TimeSpan.FromMilliseconds(200);
            _elapsedTimer.Tick += delegate
            {
                if (_runStopwatch != null) _vm.ElapsedText = _runStopwatch.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
            };

            Loaded += delegate
            {
                try { SheetsList.Focus(); } catch { }
            };
            Closing += MainWindow_Closing;
        }

        private ExportPreset FindPreset(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            for (int i = 0; i < _vm.Presets.Count; i++)
            {
                if (string.Equals(_vm.Presets[i].Name, name, StringComparison.OrdinalIgnoreCase)) return _vm.Presets[i];
            }
            return null;
        }

        // ---------------- Header actions ----------------

        private void SavePreset_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string name = PromptWindow.Ask(this, "Save preset", "Preset name:", _vm.SelectedPreset == null ? "My preset" : _vm.SelectedPreset.Name);
                if (string.IsNullOrWhiteSpace(name)) return;
                name = name.Trim();
                ExportPreset preset = _vm.CapturePreset(name);
                List<ExportPreset> stored = new List<ExportPreset>();
                for (int i = 0; i < _vm.Presets.Count; i++) stored.Add(_vm.Presets[i]);
                if (SettingsStore.UpsertPreset(stored, preset))
                {
                    _vm.Presets.Clear();
                    for (int i = 0; i < stored.Count; i++) _vm.Presets.Add(stored[i]);
                    _vm.SetSelectedPresetQuietly(FindPreset(name));
                    Log.Info("MainWindow: preset saved '" + name + "'.");
                }
                else
                {
                    MessageBox.Show(this, "The preset could not be saved. See the SheetMerge log for details.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: SavePreset failed.", ex);
                MessageBox.Show(this, "Saving the preset failed: " + ex.Message, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                AppSettings current = _context.Settings ?? new AppSettings();
                SettingsWindow window = new SettingsWindow(current, _context.AutoCad, this);
                if (window.ShowDialog() == true)
                {
                    _context.Settings = window.Settings;
                    _context.AutoCad = window.AutoCadInfo;
                    RefreshAutoCadStatus();
                }
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: Settings failed.", ex);
                MessageBox.Show(this, "Settings could not be opened: " + ex.Message, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LocateAutoCad_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string overridePath = _context.Settings == null ? null : _context.Settings.AutoCadConsolePath;
                AutoCadInfo info = AutoCadLocator.Locate(overridePath);
                _context.AutoCad = info;
                RefreshAutoCadStatus();
                if (info != null && info.IsFound)
                {
                    MessageBox.Show(this, "Found AutoCAD: " + info.VersionLabel + Environment.NewLine + info.ConsolePath, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(this, AutoCadLocator.DescribeNotFound() + Environment.NewLine + Environment.NewLine + "You can point SheetMerge at accoreconsole.exe in Settings → AutoCAD.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: Locate AutoCAD failed.", ex);
            }
        }

        private void RefreshAutoCadStatus()
        {
            if (_context.AutoCad != null && _context.AutoCad.IsFound && _context.AutoCad.IsFullAutoCad)
            {
                _vm.AutoCadFound = true;
                _vm.AutoCadLabel = "Detected: " + _context.AutoCad.VersionLabel + " (" + _context.AutoCad.ConsolePath + ")";
            }
            else
            {
                _vm.AutoCadFound = false;
                _vm.AutoCadLabel = AutoCadLocator.DescribeNotFound();
            }
        }

        // ---------------- Sheets list interactions ----------------

        private void SelectAll_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressSelectAll) return;
            try
            {
                bool select = SelectAllCheck.IsChecked == true;
                _vm.SelectAllVisible(select);
            }
            catch (Exception ex) { Log.Error("MainWindow: SelectAll failed.", ex); }
        }

        private void SheetCheck_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CheckBox checkBox = sender as CheckBox;
                if (checkBox == null) return;
                SheetRowViewModel row = checkBox.DataContext as SheetRowViewModel;
                if (row == null) return;
                int index = _vm.AllSheets.IndexOf(row);
                if (index < 0) return;

                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && _lastClickedSheetIndex >= 0)
                {
                    _vm.SelectRange(_lastClickedSheetIndex, index, row.IsChecked);
                }
                _lastClickedSheetIndex = index;
                UpdateSelectAllBox();
            }
            catch (Exception ex) { Log.Error("MainWindow: sheet range selection failed.", ex); }
        }

        private void UpdateSelectAllBox()
        {
            try
            {
                _suppressSelectAll = true;
                int visible = 0, checkedVisible = 0;
                foreach (object item in _vm.FilteredSheets)
                {
                    SheetRowViewModel row = item as SheetRowViewModel;
                    if (row == null) continue;
                    visible++;
                    if (row.IsChecked) checkedVisible++;
                }
                SelectAllCheck.IsChecked = visible > 0 && checkedVisible == visible;
                SelectAllCheck.IsIndeterminate = visible > 0 && checkedVisible > 0 && checkedVisible < visible;
            }
            catch { }
            finally { _suppressSelectAll = false; }
        }

        private void SheetsList_KeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (e.Key == Key.Space)
                {
                    SheetRowViewModel row = SheetsList.SelectedItem as SheetRowViewModel;
                    if (row != null)
                    {
                        row.IsChecked = !row.IsChecked;
                        _lastClickedSheetIndex = _vm.AllSheets.IndexOf(row);
                        UpdateSelectAllBox();
                        e.Handled = true;
                    }
                }
            }
            catch (Exception ex) { Log.Error("MainWindow: Space toggle failed.", ex); }
        }

        private void SheetsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                _dragItem = null;
                FrameworkElement handle = FindDragHandle(e.OriginalSource as DependencyObject);
                if (handle == null) return;
                _dragStartPoint = e.GetPosition(SheetsList);
                object data = handle.DataContext;
                SheetRowViewModel row = data as SheetRowViewModel;
                if (row == null) return;
                _dragItem = row;
                DragDrop.DoDragDrop(handle, row, DragDropEffects.Move);
            }
            catch (Exception ex)
            {
                Log.Warn("MainWindow: drag reorder failed (non-fatal): " + ex.Message);
            }
        }

        private FrameworkElement FindDragHandle(DependencyObject source)
        {
            DependencyObject current = source;
            while (current != null)
            {
                FrameworkElement element = current as FrameworkElement;
                if (element != null && element.Name == "DragHandle") return element;
                if (current is ListBoxItem) return null;
                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private void SheetsList_DragOver(object sender, DragEventArgs e)
        {
            try
            {
                if (_dragItem == null) { e.Effects = DragDropEffects.None; return; }
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
            catch { }
        }

        private void SheetsList_Drop(object sender, DragEventArgs e)
        {
            try
            {
                SheetRowViewModel dragged = e.Data.GetData(typeof(SheetRowViewModel)) as SheetRowViewModel;
                if (dragged == null) dragged = _dragItem;
                if (dragged == null) return;

                Point position = e.GetPosition(SheetsList);
                int insertIndex = IndexFromPoint(position);
                int oldIndex = _vm.AllSheets.IndexOf(dragged);
                if (oldIndex < 0) return;
                if (insertIndex < 0) insertIndex = _vm.AllSheets.Count;
                if (insertIndex > oldIndex) insertIndex--;
                if (insertIndex == oldIndex) return;

                _vm.AllSheets.RemoveAt(oldIndex);
                _vm.AllSheets.Insert(insertIndex, dragged);
                _vm.RefreshSheetFilter();
                _vm.NotifySelectionChanged();
                SheetsList.SelectedItem = dragged;
            }
            catch (Exception ex)
            {
                Log.Warn("MainWindow: drop reorder failed (non-fatal): " + ex.Message);
            }
            finally
            {
                _dragItem = null;
            }
        }

        private int IndexFromPoint(System.Windows.Point position)
        {
            for (int i = 0; i < SheetsList.Items.Count; i++)
            {
                ListBoxItem container = SheetsList.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
                if (container == null) continue;
                Rect bounds = container.TransformToAncestor(SheetsList).Transform(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
                if (position.Y >= bounds.Top && position.Y <= bounds.Bottom)
                {
                    object item = SheetsList.Items[i];
                    return _vm.AllSheets.IndexOf(item as SheetRowViewModel);
                }
            }
            return -1;
        }

        // ---------------- Output actions ----------------

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description = "Choose where to save the merged DWG";
                    dialog.ShowNewFolderButton = true;
                    string current = (_vm.Folder ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(current) && Directory.Exists(current)) dialog.SelectedPath = current;
                    if (dialog.ShowDialog(new Win32Owner(this)) == System.Windows.Forms.DialogResult.OK)
                    {
                        _vm.Folder = dialog.SelectedPath;
                        _vm.ValidateFolderInline();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: folder browse failed.", ex);
                MessageBox.Show(this, "The folder picker failed: " + ex.Message, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) { _vm.ZoomIn(); }
        private void ZoomOut_Click(object sender, RoutedEventArgs e) { _vm.ZoomOut(); }
        private void ZoomFit_Click(object sender, RoutedEventArgs e) { _vm.ZoomFit(); }

        // ---------------- Export flow ----------------

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            StartExportAsync(false);
        }

        private void RetryFailed_Click(object sender, RoutedEventArgs e)
        {
            StartExportAsync(true);
        }

        private async void StartExportAsync(bool reusePreviousRun)
        {
            ExportOrchestrator orchestrator = null;
            try
            {
                if (_vm.Running) return;

                ExportRunRequest request = BuildRequest(reusePreviousRun);
                if (request == null) return;

                // Pre-flight: show problems before anything starts (spec §5.2).
                List<PreflightIssue> issues = RunPreflight(request);
                bool hasError = false;
                for (int i = 0; i < issues.Count; i++) if (issues[i].Severity == IssueSeverity.Error) hasError = true;
                if (issues.Count > 0)
                {
                    PreflightWindow preflight = new PreflightWindow(issues, this);
                    bool? proceed = preflight.ShowDialog();
                    if (proceed != true) return;
                    if (hasError)
                    {
                        MessageBox.Show(this, "Please fix the blocking problems above, then export again.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                _lastRequest = request;
                _vm.State = "Progress";
                List<SheetRowViewModel> selectedRows = _vm.SelectedSheetsInOrder();
                _vm.BeginRun(selectedRows);
                _vm.ProgressText = "Preparing…";
                _vm.Step1State = "Working";

                _runCancellation = new CancellationTokenSource();
                _runStopwatch = Stopwatch.StartNew();
                _elapsedTimer.Start();

                orchestrator = new ExportOrchestrator(Dispatcher);
                Action<RunStage, int, int> stageHandler = delegate (RunStage stage, int done, int total)
                {
                    MarshalToUi(delegate
                    {
                        if (stage == RunStage.ExportingFromRevit)
                        {
                            _vm.Step1State = "Working";
                            _vm.ProgressText = total > 0 ? ("Sheet " + Math.Min(done + 1, total) + " of " + total + " — exporting from Revit") : "Exporting from Revit";
                            _vm.OverallPercent = total > 0 ? (done * 55.0 / total) : 0;
                        }
                        else if (stage == RunStage.MergingInAutoCad)
                        {
                            _vm.Step1State = "Done";
                            _vm.Step2State = "Working";
                            _vm.ProgressText = "Merging in AutoCAD (core console)…";
                            _vm.OverallPercent = Math.Max(_vm.OverallPercent, 60);
                        }
                        else
                        {
                            _vm.Step2State = _vm.Step2State == "Working" ? "Done" : _vm.Step2State;
                            _vm.Step3State = "Working";
                            _vm.ProgressText = "Verifying and saving…";
                            _vm.OverallPercent = 92;
                        }
                    });
                };
                Action<SheetRunStatus> statusHandler = delegate (SheetRunStatus status)
                {
                    MarshalToUi(delegate { _vm.SetRunStatus(status.SheetNumber, status.Status); });
                };
                Action<string> logHandler = delegate (string line)
                {
                    MarshalToUi(delegate { _vm.ProgressText = "Merging in AutoCAD (core console)…"; });
                };
                orchestrator.StageProgress += stageHandler;
                orchestrator.SheetStatusChanged += statusHandler;
                orchestrator.MergeLogLine += logHandler;

                ExportRunResult result = await orchestrator.RunAsync(request, _runCancellation.Token);

                orchestrator.StageProgress -= stageHandler;
                orchestrator.SheetStatusChanged -= statusHandler;
                orchestrator.MergeLogLine -= logHandler;

                _vm.Step1State = "Done";
                _vm.Step2State = result.Merged ? "Done" : (result.MergeResult == null ? "Skipped" : "Working");
                _vm.Step3State = "Done";
                _vm.OverallPercent = 100;
                _elapsedTimer.Stop();
                if (_runStopwatch != null) _vm.ElapsedText = _runStopwatch.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
                _runStopwatch = null;

                _lastResult = result;
                ShowResult(result, request);
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: export run failed unexpectedly (Revit itself is unaffected).", ex);
                try
                {
                    if (_elapsedTimer != null) _elapsedTimer.Stop();
                    _vm.EndRun();
                    _vm.State = "Result";
                    _vm.ResultTitle = "Export did not complete";
                    _vm.ResultSummary = "Something went wrong during export: " + ex.Message + " Your Revit model was not modified. The SheetMerge log (" + SettingsStore.LogDirectory + ") has details you can send for support.";
                    _vm.ResultWarnings.Clear();
                    _vm.ShowOpenDwg = false;
                    _vm.ShowRetry = false;
                }
                catch { }
            }
            finally
            {
                try { _vm.EndRun(); } catch { }
                try { if (_runCancellation != null) { _runCancellation.Dispose(); _runCancellation = null; } } catch { }
            }
        }

        private void MarshalToUi(Action action)
        {
            try
            {
                if (action == null) return;
                if (Dispatcher.CheckAccess()) action();
                else Dispatcher.BeginInvoke(action);
            }
            catch { }
        }

        private ExportRunRequest BuildRequest(bool reusePreviousRun)
        {
            List<SheetRowViewModel> selectedRows = _vm.SelectedSheetsInOrder();
            if (selectedRows.Count == 0)
            {
                MessageBox.Show(this, "Select at least one sheet first.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }

            Dictionary<long, SheetSelectionInfo> infoById = new Dictionary<long, SheetSelectionInfo>();
            if (_context.Sheets != null)
            {
                for (int i = 0; i < _context.Sheets.Count; i++) infoById[_context.Sheets[i].ElementId] = _context.Sheets[i];
            }
            List<SheetSelectionInfo> selectedInfos = new List<SheetSelectionInfo>();
            for (int i = 0; i < selectedRows.Count; i++)
            {
                SheetSelectionInfo info;
                if (infoById.TryGetValue(selectedRows[i].ElementId, out info) && info != null) selectedInfos.Add(info);
                else
                {
                    info = new SheetSelectionInfo();
                    info.ElementId = selectedRows[i].ElementId;
                    info.SheetNumber = selectedRows[i].SheetNumber;
                    info.SheetName = selectedRows[i].SheetName;
                    info.DisciplineKey = selectedRows[i].DisciplineKey;
                    selectedInfos.Add(info);
                }
            }

            string folder = (_vm.Folder ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(folder))
            {
                MessageBox.Show(this, "Choose an output folder first.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            string presetName = _vm.SelectedPreset == null ? "Custom" : _vm.SelectedPreset.Name;
            string baseName = NameRules.ApplyFileNameTemplate(_vm.FileName, _context.ProjectName, presetName, DateTime.UtcNow, selectedInfos.Count);
            string outputPath = Path.Combine(folder, baseName + ".dwg");

            string pluginDll = _context.AutoCadPluginDllPath;
            if (_context.AutoCad != null && _context.AutoCad.IsFound)
            {
                pluginDll = ResolvePluginPath(_context.AutoCad);
            }

            ExportRunRequest request = new ExportRunRequest();
            request.Document = _context.Document;
            request.SelectedSheets = selectedInfos;
            request.ProjectName = _context.ProjectName;
            request.RevitVersion = _context.RevitVersionNumber;
            request.OutputFolder = folder;
            request.OutputFilePath = outputPath;
            request.ExportSetupName = _vm.SelectedExportSetupName;
            request.OutputMode = _vm.OutputMode;
            request.Arrangement = _vm.Arrangement;
            request.ScaleMode = _vm.ScaleMode;
            request.DwgVersion = _vm.DwgVersion;
            request.GapMm = _vm.ParsedGapMm();
            request.GapIsAuto = _vm.GapIsAuto;
            request.ItemsPerRow = _vm.ParsedItemsPerRow();
            request.LayoutsUseSheetNumberPrefix = _vm.LayoutsUseSheetNumberPrefix;
            request.PresetName = presetName;
            request.AutoCad = _context.AutoCad;
            request.AutoCadPluginDllPath = pluginDll;
            request.MergeTimeoutMinutes = _context.Settings == null ? 20 : _context.Settings.MergeTimeoutMinutes;
            if (_context.Settings != null) request.KeepTempAlways = _context.Settings.KeepTempAlways;

            if (reusePreviousRun && _lastResult != null)
            {
                request.ReuseWorkspace = true;
                request.ExistingWorkspacePath = _lastResult.WorkspacePath;
                request.PreviousEntries = _lastResult.Entries;
            }
            return request;
        }

        private string ResolvePluginPath(AutoCadInfo autoCad)
        {
            try
            {
                string assemblyDir = Path.GetDirectoryName(typeof(MainWindow).Assembly.Location);
                if (string.IsNullOrEmpty(assemblyDir)) return _context.AutoCadPluginDllPath;
                string candidate = Path.Combine(assemblyDir, "AutoCAD", autoCad.PluginFlavorFolder, "SheetMerge.AutoCAD.dll");
                return candidate;
            }
            catch { return _context.AutoCadPluginDllPath; }
        }

        private List<PreflightIssue> RunPreflight(ExportRunRequest request)
        {
            PreflightContext ctx = new PreflightContext();
            ctx.TotalSheetsInProject = _vm.TotalCount;
            ctx.SelectedSheets = request.SelectedSheets;
            ctx.OutputFolder = request.OutputFolder;
            ctx.OutputFilePath = request.OutputFilePath;
            ctx.AutoCadFound = request.AutoCad != null && request.AutoCad.IsFound && request.AutoCad.IsFullAutoCad
                && !string.IsNullOrEmpty(request.AutoCadPluginDllPath) && File.Exists(request.AutoCadPluginDllPath);
            ctx.AutoCadLabel = ctx.AutoCadFound ? request.AutoCad.VersionLabel : AutoCadLocator.DescribeNotFound();

            // Planned layout names (same rules the exporter will apply).
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ctx.PlannedLayoutNames = new List<string>();
            for (int i = 0; i < request.SelectedSheets.Count; i++)
            {
                SheetSelectionInfo sheet = request.SelectedSheets[i];
                bool changed;
                string desired = NameRules.SanitizeLayoutName(sheet.SheetName, out changed);
                if (request.LayoutsUseSheetNumberPrefix && !string.IsNullOrEmpty(sheet.SheetNumber))
                {
                    bool changed2;
                    desired = NameRules.SanitizeLayoutName(sheet.SheetNumber + " - " + desired, out changed2);
                }
                ctx.PlannedLayoutNames.Add(NameRules.MakeUniqueLayoutName(desired, used));
            }

            return PreflightChecker.Check(ctx);
        }

        private void ShowResult(ExportRunResult result, ExportRunRequest request)
        {
            _vm.EndRun();
            _vm.State = "Result";
            _vm.ResultWarnings.Clear();

            int total = result.Entries == null ? 0 : result.Entries.Count;
            int failures = ExportOrchestrator.CountFailures(result);
            int succeeded = Math.Max(total - failures, 0);

            if (result.Cancelled)
            {
                _vm.ResultTitle = "Export cancelled";
                _vm.ResultSummary = "The run was cancelled after " + result.ElapsedSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + " s. " + succeeded + " of " + total + " sheets were exported to temporary DWGs" + (result.WorkspaceKept ? " (kept at " + result.WorkspacePath + ")" : "") + ". Nothing was merged. Your Revit model was not modified.";
                _vm.ShowOpenDwg = false;
                _vm.ShowRetry = total > 0;
            }
            else if (!string.IsNullOrEmpty(result.FatalError))
            {
                _vm.ResultTitle = "Export did not complete";
                _vm.ResultSummary = result.FatalError;
                _vm.ShowOpenDwg = false;
                _vm.ShowRetry = failures > 0;
            }
            else if (result.Merged && failures == 0)
            {
                _vm.ResultTitle = "Merged DWG created";
                _vm.ResultSummary = succeeded + " of " + total + " sheets merged into one file (" + DwgVersionInfo.ShortName(request.DwgVersion) + ") in "
                    + result.ElapsedSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s."
                    + Environment.NewLine + result.OutputPath
                    + Environment.NewLine + (result.MergeResult != null && result.MergeResult.LayerCheckPassed ? "Layer check passed — layers and colours match the Revit export." : "See the report for the layer check result.");
                _vm.ShowOpenDwg = File.Exists(result.OutputPath);
                _vm.ShowRetry = false;
            }
            else if (result.Merged)
            {
                _vm.ResultTitle = "Merged with problems";
                _vm.ResultSummary = succeeded + " of " + total + " sheets merged; " + failures + " need attention (" + DwgVersionInfo.ShortName(request.DwgVersion) + ", "
                    + result.ElapsedSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s)."
                    + Environment.NewLine + result.OutputPath;
                _vm.ShowOpenDwg = File.Exists(result.OutputPath);
                _vm.ShowRetry = failures > 0;
            }
            else if (result.SeparateDwgsExported)
            {
                _vm.ResultTitle = "Separate DWGs exported";
                _vm.ResultSummary = succeeded + " of " + total + " sheets were exported as individual DWGs in "
                    + result.ElapsedSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s."
                    + Environment.NewLine + result.SeparateFolder
                    + Environment.NewLine + "They were not merged into a single file. Temporary files were kept so you can retry the merge.";
                _vm.ShowOpenDwg = false;
                _vm.ShowRetry = true;
            }
            else
            {
                _vm.ResultTitle = "Export finished with problems";
                _vm.ResultSummary = succeeded + " of " + total + " sheets succeeded in " + result.ElapsedSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s. See the warnings below and the report.";
                _vm.ShowOpenDwg = File.Exists(result.OutputPath);
                _vm.ShowRetry = failures > 0;
            }

            if (result.GeneralWarnings != null)
            {
                for (int i = 0; i < result.GeneralWarnings.Count; i++) _vm.ResultWarnings.Add(result.GeneralWarnings[i]);
            }
            if (result.MergeResult != null && result.MergeResult.Sheets != null)
            {
                for (int i = 0; i < result.MergeResult.Sheets.Count; i++)
                {
                    SheetMergeOutcome s = result.MergeResult.Sheets[i];
                    if (s == null) continue;
                    if (!string.IsNullOrEmpty(s.Error)) _vm.ResultWarnings.Add(s.SheetNumber + ": " + s.Error);
                }
            }
            if (result.WorkspaceKept && !string.IsNullOrEmpty(result.WorkspacePath))
            {
                _vm.ResultWarnings.Add("Temporary files kept at " + result.WorkspacePath);
            }
            if (!string.IsNullOrEmpty(result.ReportPath))
            {
                _vm.ResultWarnings.Add("Report: " + result.ReportPath);
            }
        }

        private void CancelRun_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_runCancellation != null && !_runCancellation.IsCancellationRequested)
                {
                    _runCancellation.Cancel();
                    _vm.ProgressText = "Cancelling…";
                }
            }
            catch (Exception ex) { Log.Warn("MainWindow: cancel failed: " + ex.Message); }
        }

        // ---------------- Result actions ----------------

        private void OpenDwg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = _lastResult == null ? null : _lastResult.OutputPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show(this, "The merged DWG could not be found.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: Open DWG failed.", ex);
                MessageBox.Show(this, "The DWG could not be opened: " + ex.Message, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string folder = _vm.Folder;
                string path = _lastResult == null ? null : _lastResult.OutputPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) folder = Path.GetDirectoryName(path);
                else if (_lastResult != null && !string.IsNullOrEmpty(_lastResult.SeparateFolder)) folder = _lastResult.SeparateFolder;
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", Quote(folder)) { UseShellExecute = true });
                }
            }
            catch (Exception ex) { Log.Error("MainWindow: Open folder failed.", ex); }
        }

        private void ViewReport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string report = _lastResult == null ? null : _lastResult.ReportPath;
                if (!string.IsNullOrEmpty(report) && File.Exists(report))
                {
                    Process.Start(new ProcessStartInfo(report) { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show(this, "No report file is available for this run.", "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                Log.Error("MainWindow: View report failed.", ex);
                MessageBox.Show(this, "The report could not be opened: " + ex.Message, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vm.Running)
                {
                    CancelRun_Click(sender, e);
                    return;
                }
                Close();
            }
            catch (Exception ex) { Log.Warn("MainWindow: close failed: " + ex.Message); }
        }

        private static string Quote(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
        }

        // ---------------- Keyboard ----------------

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            try
            {
                if (e.Key == Key.Enter && _vm.IsMainState && _vm.CanExport && !(Keyboard.FocusedElement is TextBox))
                {
                    Export_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Escape)
                {
                    if (_vm.Running)
                    {
                        CancelRun_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                    }
                    else if (_vm.IsProgressState)
                    {
                        CancelRun_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                    }
                    else
                    {
                        Close();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("MainWindow: key handling failed (non-fatal): " + ex.Message);
            }
            base.OnPreviewKeyDown(e);
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            try
            {
                if (_vm != null && _vm.Running)
                {
                    // Never abandon a half-finished run by closing: cancel it instead and
                    // keep the window open until the pipeline has actually stopped.
                    e.Cancel = true;
                    try { if (_runCancellation != null) _runCancellation.Cancel(); } catch { }
                    try { _vm.ProgressText = "Cancelling… the window will close when the run has stopped."; } catch { }
                    return;
                }

                AppSettings settings = _context.Settings ?? new AppSettings();
                if (_vm != null)
                {
                    settings.LastFolder = _vm.Folder;
                    settings.LastPresetName = _vm.SelectedPreset == null ? string.Empty : _vm.SelectedPreset.Name;
                    settings.LastExportSetupName = _vm.SelectedExportSetupName;
                    settings.FileNameTemplate = _vm.FileName;
                    settings.LayoutsUseSheetNumberPrefix = _vm.LayoutsUseSheetNumberPrefix;
                    settings.DefaultDwgVersion = _vm.DwgVersion;
                }
                settings.WindowWidth = Width;
                settings.WindowHeight = Height;
                _context.Settings = settings;
                SettingsStore.SaveSettings(settings);
            }
            catch (Exception ex)
            {
                Log.Warn("MainWindow: saving settings on close failed (non-fatal): " + ex.Message);
            }
        }
    }

    /// <summary>Adapts a WPF window for WinForms dialogs so they stay in front of the modal owner.</summary>
    internal sealed class Win32Owner : System.Windows.Forms.IWin32Window
    {
        private readonly Window _owner;

        public Win32Owner(Window owner)
        {
            _owner = owner;
        }

        public IntPtr Handle
        {
            get
            {
                try
                {
                    if (_owner == null) return IntPtr.Zero;
                    return new System.Windows.Interop.WindowInteropHelper(_owner).Handle;
                }
                catch { return IntPtr.Zero; }
            }
        }
    }
}
