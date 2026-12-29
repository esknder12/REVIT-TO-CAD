using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>Snapshot of everything a run needs. Plain data only — safe to build once and reuse.</summary>
    public class ExportRunRequest
    {
        public Document Document;
        public List<SheetSelectionInfo> SelectedSheets;
        public string ProjectName;
        public string RevitVersion;
        public string OutputFolder;
        public string OutputFilePath;
        public string ExportSetupName;
        public OutputMode OutputMode;
        public ArrangementMode Arrangement;
        public ScaleMode ScaleMode;
        public DwgFileVersion DwgVersion;
        public double GapMm;
        public bool GapIsAuto;
        public int ItemsPerRow;
        public bool LayoutsUseSheetNumberPrefix;
        public string PresetName;
        public AutoCadInfo AutoCad;
        public string AutoCadPluginDllPath;
        public int MergeTimeoutMinutes;
        public bool KeepTempAlways;
        /// <summary>When true (Retry failed), successful temp DWGs from the previous run are reused.</summary>
        public bool ReuseWorkspace;
        public string ExistingWorkspacePath;
        public List<SheetManifestEntry> PreviousEntries;

        public string FolderForRun()
        {
            return string.IsNullOrWhiteSpace(OutputFolder) ? Path.GetTempPath() : OutputFolder;
        }
    }

    public class ExportRunResult
    {
        public bool Cancelled;
        public bool Merged;
        public bool SeparateDwgsExported;
        public string SeparateFolder;
        public string OutputPath;
        public string ReportPath;
        public string WorkspacePath;
        public bool WorkspaceKept;
        public double ElapsedSeconds;
        public MergeResult MergeResult;
        public List<SheetManifestEntry> Entries;
        public List<string> GeneralWarnings;
        public string FatalError;

        public ExportRunResult()
        {
            Entries = new List<SheetManifestEntry>();
            GeneralWarnings = new List<string>();
            FatalError = string.Empty;
            OutputPath = string.Empty;
            ReportPath = string.Empty;
            WorkspacePath = string.Empty;
            SeparateFolder = string.Empty;
        }
    }

    public enum RunStage
    {
        ExportingFromRevit = 0,
        MergingInAutoCad = 1,
        VerifyingAndSaving = 2
    }

    public class SheetRunStatus
    {
        public string SheetNumber;
        public string SheetName;
        public string Status; // Waiting / Working / Done / Failed / Skipped

        public SheetRunStatus()
        {
            SheetNumber = string.Empty;
            SheetName = string.Empty;
            Status = "Waiting";
        }
    }

    /// <summary>
    /// Coordinates the three pipeline stages.
    ///
    /// Crash-safety rules enforced here:
    ///  * Stage 1 (Revit export) runs entirely on the Revit UI thread, one sheet at a time,
    ///    each sheet in its own try/catch. Revit API calls are never made from a worker thread.
    ///  * The document is never modified (export is read-only) and no transaction is opened.
    ///  * Stage 2 (merge) is a separate AutoCAD process; a fault there cannot crash Revit.
    ///  * One failed sheet never stops the run; partial temp files are validated and discarded.
    ///  * Temp workspace is created uniquely per run and only ever deleted inside %TEMP%\SheetMerge.
    /// </summary>
    public class ExportOrchestrator
    {
        private readonly Dispatcher _dispatcher;

        public ExportOrchestrator(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
        }

        public event Action<RunStage, int, int> StageProgress;
        public event Action<SheetRunStatus> SheetStatusChanged;
        public event Action<string> MergeLogLine;

        public async Task<ExportRunResult> RunAsync(ExportRunRequest request, CancellationToken cancellationToken)
        {
            ExportRunResult result = new ExportRunResult();
            Stopwatch stopwatch = Stopwatch.StartNew();
            string workspace = null;

            try
            {
                if (request == null || request.Document == null)
                {
                    result.FatalError = "No active Revit document was available.";
                    return result;
                }
                if (request.SelectedSheets == null || request.SelectedSheets.Count == 0)
                {
                    result.FatalError = "No sheets were selected.";
                    return result;
                }

                workspace = ResolveWorkspace(request);
                result.WorkspacePath = workspace;
                Directory.CreateDirectory(workspace);
                Log.Info("ExportOrchestrator: run started, workspace=" + workspace + ", sheets=" + request.SelectedSheets.Count);

                // ---- Stage 1: export from Revit (UI thread, synchronous per sheet) ----
                RaiseStage(RunStage.ExportingFromRevit, 0, request.SelectedSheets.Count);
                List<SheetManifestEntry> entries = ExportStage(request, workspace, cancellationToken, result);
                result.Entries = entries;

                if (cancellationToken != null && cancellationToken.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    result.GeneralWarnings.Add("Export was cancelled. Temporary DWGs exported so far were kept in '" + workspace + "'.");
                    result.WorkspaceKept = true;
                    return result;
                }

                int exportedOk = 0;
                for (int i = 0; i < entries.Count; i++) if (File.Exists(entries[i].SourceDwgPath)) exportedOk++;
                if (exportedOk == 0)
                {
                    result.FatalError = "No sheets could be exported from Revit. See the log for details.";
                    result.WorkspaceKept = true;
                    return result;
                }

                // ---- Stage 2: merge in AutoCAD (separate process) ----
                bool autoCadUsable = request.AutoCad != null && request.AutoCad.IsFound && request.AutoCad.IsFullAutoCad
                    && !string.IsNullOrEmpty(request.AutoCadPluginDllPath) && File.Exists(request.AutoCadPluginDllPath);

                if (autoCadUsable)
                {
                    RaiseStage(RunStage.MergingInAutoCad, 0, exportedOk);
                    MergeResult mergeResult = await RunMergeStageAsync(request, entries, workspace, cancellationToken, result).ConfigureAwait(false);
                    result.MergeResult = mergeResult;
                }
                else
                {
                    result.GeneralWarnings.Add(request.AutoCad == null || !request.AutoCad.IsFound
                        ? AutoCadLocator.DescribeNotFound() + " Separate DWGs were exported instead."
                        : "The SheetMerge AutoCAD merge plug-in (" + request.AutoCadPluginDllPath + ") was not found next to the add-in. Separate DWGs were exported instead; reinstall SheetMerge to enable merging.");
                }

                // ---- Stage 3: verify + report ----
                RaiseStage(RunStage.VerifyingAndSaving, 0, 1);
                result.ElapsedSeconds = stopwatch.Elapsed.TotalSeconds;
                FinaliseResult(request, entries, result, workspace);

                bool fullSuccess = !result.Cancelled
                    && string.IsNullOrEmpty(result.FatalError)
                    && result.Merged
                    && CountFailures(result) == 0;
                if (fullSuccess && !request.KeepTempAlways)
                {
                    if (TryDeleteWorkspace(workspace))
                    {
                        result.WorkspaceKept = false;
                        Log.Info("ExportOrchestrator: temp workspace cleaned up.");
                    }
                    else
                    {
                        result.WorkspaceKept = true;
                        result.GeneralWarnings.Add("The merged DWG was created, but the temporary folder '" + workspace + "' could not be removed (a file may be locked). It can be deleted manually.");
                    }
                }
                else
                {
                    result.WorkspaceKept = true;
                }
                return result;
            }
            catch (Exception ex)
            {
                Log.Error("ExportOrchestrator: run failed unexpectedly (Revit itself is unaffected).", ex);
                result.FatalError = "The export run stopped unexpectedly: " + ex.Message + " Your Revit model was not modified. Temporary files were kept for diagnosis.";
                result.WorkspaceKept = !string.IsNullOrEmpty(workspace);
                return result;
            }
            finally
            {
                stopwatch.Stop();
                result.ElapsedSeconds = stopwatch.Elapsed.TotalSeconds;
            }
        }

        private string ResolveWorkspace(ExportRunRequest request)
        {
            if (request.ReuseWorkspace && !string.IsNullOrEmpty(request.ExistingWorkspacePath) && Directory.Exists(request.ExistingWorkspacePath))
            {
                return request.ExistingWorkspacePath;
            }
            string runId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            return Path.Combine(Path.GetTempPath(), "SheetMerge", runId);
        }

        private List<SheetManifestEntry> ExportStage(ExportRunRequest request, string workspace, CancellationToken cancellationToken, ExportRunResult result)
        {
            List<SheetManifestEntry> entries = new List<SheetManifestEntry>();
            HashSet<string> usedLayoutNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Dictionary<long, SheetManifestEntry> previousById = new Dictionary<long, SheetManifestEntry>();
            if (request.ReuseWorkspace && request.PreviousEntries != null)
            {
                for (int i = 0; i < request.PreviousEntries.Count; i++)
                {
                    SheetManifestEntry prev = request.PreviousEntries[i];
                    if (prev != null)
                    {
                        previousById[prev.ElementId] = prev;
                        string err;
                        if (!string.IsNullOrEmpty(prev.SourceDwgPath) && RevitDwgExporter.ValidateDwgFile(prev.SourceDwgPath, out err))
                        {
                            if (!string.IsNullOrEmpty(prev.LayoutName)) usedLayoutNames.Add(prev.LayoutName);
                        }
                    }
                }
            }

            for (int i = 0; i < request.SelectedSheets.Count; i++)
            {
                SheetSelectionInfo sheet = request.SelectedSheets[i];
                RaiseSheetStatus(sheet, "Working");

                if (cancellationToken != null && cancellationToken.IsCancellationRequested)
                {
                    RaiseSheetStatus(sheet, "Skipped");
                    continue;
                }

                // Retry-failed reuse: keep a previously successful export untouched.
                SheetManifestEntry previous;
                string validationError;
                if (request.ReuseWorkspace
                    && previousById.TryGetValue(sheet.ElementId, out previous)
                    && previous != null
                    && RevitDwgExporter.ValidateDwgFile(previous.SourceDwgPath, out validationError))
                {
                    previous.IncludeLayout = request.OutputMode != OutputMode.ModelSpaceOnly;
                    previous.IncludeModelSpace = request.OutputMode != OutputMode.LayoutsOnly;
                    entries.Add(previous);
                    RaiseSheetStatus(sheet, "Done");
                    RaiseStage(RunStage.ExportingFromRevit, i + 1, request.SelectedSheets.Count);
                    PumpDispatcher();
                    continue;
                }

                SheetExportOutcome outcome = RevitDwgExporter.ExportSheet(
                    request.Document, sheet, request.ExportSetupName, workspace, i + 1,
                    request.OutputMode, request.ScaleMode, request.LayoutsUseSheetNumberPrefix,
                    usedLayoutNames, cancellationToken);

                entries.Add(outcome.Entry);
                if (outcome.Success)
                {
                    RaiseSheetStatus(sheet, "Done");
                }
                else
                {
                    RaiseSheetStatus(sheet, "Failed");
                    result.GeneralWarnings.Add("Sheet " + sheet.SheetNumber + " was not exported: " + outcome.Error);
                }
                RaiseStage(RunStage.ExportingFromRevit, i + 1, request.SelectedSheets.Count);
                PumpDispatcher();
            }
            return entries;
        }

        private async Task<MergeResult> RunMergeStageAsync(ExportRunRequest request, List<SheetManifestEntry> entries, string workspace, CancellationToken cancellationToken, ExportRunResult result)
        {
            // Host scaffold: the AutoCAD plug-in opens a copy of the first exported DWG and
            // merges the rest into it, so layers/styles start out exactly as Revit exported.
            string hostPath = PrepareHostDwg(entries, workspace);
            if (string.IsNullOrEmpty(hostPath))
            {
                result.GeneralWarnings.Add("A host DWG for the merge could not be prepared; separate DWGs were exported instead.");
                return null;
            }

            string outputPath = request.OutputFilePath;
            if (string.IsNullOrEmpty(outputPath))
            {
                result.GeneralWarnings.Add("No output file path was set; separate DWGs were exported instead.");
                return null;
            }
            string outputFolder = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputFolder))
            {
                try { Directory.CreateDirectory(outputFolder); } catch { }
            }

            MergeManifest manifest = new MergeManifest();
            manifest.ProjectName = request.ProjectName;
            manifest.OutputPath = outputPath;
            manifest.OutputDwgVersion = DwgVersionInfo.AutoCadMemberName(request.DwgVersion);
            manifest.OutputMode = request.OutputMode;
            manifest.Arrangement = request.Arrangement;
            manifest.GapMm = request.GapMm;
            manifest.GapIsAuto = request.GapIsAuto;
            manifest.ItemsPerRow = request.ItemsPerRow;
            manifest.ScaleMode = request.ScaleMode;
            manifest.ExportSetupName = request.ExportSetupName;
            manifest.HostDwgPath = hostPath;
            manifest.CreatedUtc = DateTime.UtcNow;
            manifest.Sheets = entries;

            string manifestPath = Path.Combine(workspace, "manifest.json");
            if (!JsonStore.Save<MergeManifest>(manifestPath, manifest))
            {
                result.GeneralWarnings.Add("The merge manifest could not be written; separate DWGs were exported instead.");
                return null;
            }

            TimeSpan timeout = TimeSpan.FromMinutes(request.MergeTimeoutMinutes < 1 ? 20 : request.MergeTimeoutMinutes);
            MergeProcessResult processResult = await MergeProcessRunner.RunMergeAsync(
                request.AutoCad.ConsolePath,
                request.AutoCadPluginDllPath,
                manifestPath,
                hostPath,
                workspace,
                timeout,
                cancellationToken,
                delegate (string line) { RaiseMergeLog(line); }).ConfigureAwait(false);

            if (processResult.Cancelled)
            {
                result.Cancelled = true;
                result.GeneralWarnings.Add("The AutoCAD merge was cancelled. Temporary DWGs were kept in '" + workspace + "'.");
                return null;
            }

            MergeResult mergeResult = MergeProcessRunner.ReadResult(manifestPath);
            if (mergeResult == null)
            {
                string detail = !string.IsNullOrEmpty(processResult.Error)
                    ? processResult.Error
                    : "AutoCAD core console exited (code " + processResult.ExitCode + ") without running the merge command.";
                string tail = LastLogLine(processResult.LogTail);
                Log.Error("ExportOrchestrator: merge produced no result. exit=" + processResult.ExitCode + " detail=" + detail + " lastConsoleLine=" + tail);
                result.GeneralWarnings.Add("The AutoCAD merge did not produce a result. " + detail
                    + (string.IsNullOrEmpty(tail) ? string.Empty : " Last console output: " + tail)
                    + " Merge log kept at '" + Path.Combine(workspace, "accoreconsole.log") + "'. Separate DWGs were exported instead.");
                return null;
            }
            if (!string.IsNullOrEmpty(processResult.Error) && !mergeResult.Success)
            {
                result.GeneralWarnings.Add(processResult.Error);
            }
            return mergeResult;
        }

        private static string LastLogLine(string logTail)
        {
            if (string.IsNullOrEmpty(logTail)) return string.Empty;
            string[] lines = logTail.Split(new string[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = (lines[i] ?? string.Empty).Trim();
                if (line.Length == 0) continue;
                if (line.Length > 220) line = line.Substring(line.Length - 220);
                return line;
            }
            return string.Empty;
        }

        private string PrepareHostDwg(List<SheetManifestEntry> entries, string workspace)
        {
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    string src = entries[i].SourceDwgPath;
                    string err;
                    if (!string.IsNullOrEmpty(src) && RevitDwgExporter.ValidateDwgFile(src, out err))
                    {
                        string hostPath = Path.Combine(workspace, "host.dwg");
                        File.Copy(src, hostPath, true);
                        return hostPath;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("ExportOrchestrator: host DWG preparation failed.", ex);
            }
            return null;
        }

        private void FinaliseResult(ExportRunRequest request, List<SheetManifestEntry> entries, ExportRunResult result, string workspace)
        {
            MergeResult merge = result.MergeResult;

            if (merge != null && merge.Success && File.Exists(request.OutputFilePath))
            {
                result.Merged = true;
                result.OutputPath = request.OutputFilePath;
            }
            else
            {
                // Fallback required by the specification: if AutoCAD is unavailable or the
                // merge fails, the user still gets one DWG per sheet.
                string separateFolder = request.FolderForRun();
                int copied = ExportSeparateDwgs(entries, separateFolder);
                if (copied > 0)
                {
                    result.SeparateDwgsExported = true;
                    result.SeparateFolder = separateFolder;
                    if (merge == null || !merge.Success)
                    {
                        result.GeneralWarnings.Add("Individual DWGs were saved into '" + separateFolder + "' as a fallback. Temporary files were kept so the merge can be retried.");
                    }
                }
            }

            ExportReport report = new ExportReport();
            report.CreatedUtc = DateTime.UtcNow;
            report.ProjectName = request.ProjectName;
            report.RevitVersion = request.RevitVersion;
            report.ExportSetupName = request.ExportSetupName;
            report.OutputPath = result.Merged ? result.OutputPath : request.FolderForRun();
            report.DwgVersion = DwgVersionInfo.DisplayName(request.DwgVersion);
            report.OutputMode = DescribeOutputMode(request.OutputMode);
            report.Arrangement = ArrangementEngine.Describe(request.Arrangement, request.ItemsPerRow, entries.Count);
            report.GapMm = request.GapMm;
            report.ScaleMode = request.ScaleMode == ScaleMode.RealSize ? "Real size (1:1)" : "Paper size";
            report.AutoCadVersion = merge == null ? string.Empty : merge.AutoCadVersion;
            report.Merged = result.Merged;
            report.SeparateDwgsExported = result.SeparateDwgsExported;
            report.LayerCheckPassed = merge != null && merge.LayerCheckPassed;
            report.AuditPassed = merge != null && merge.AuditPassed;
            report.ElapsedSeconds = result.ElapsedSeconds;
            report.GeneralWarnings = new List<string>(result.GeneralWarnings);
            if (merge != null && merge.Warnings != null) report.GeneralWarnings.AddRange(merge.Warnings);

            // Combine export-stage entries with merge outcomes, sheet by sheet.
            Dictionary<string, SheetMergeOutcome> byNumber = new Dictionary<string, SheetMergeOutcome>(StringComparer.OrdinalIgnoreCase);
            if (merge != null && merge.Sheets != null)
            {
                for (int i = 0; i < merge.Sheets.Count; i++)
                {
                    if (merge.Sheets[i] != null && !string.IsNullOrEmpty(merge.Sheets[i].SheetNumber))
                    {
                        byNumber[merge.Sheets[i].SheetNumber] = merge.Sheets[i];
                    }
                }
            }

            for (int i = 0; i < entries.Count; i++)
            {
                SheetManifestEntry entry = entries[i];
                SheetMergeOutcome outcome;
                if (byNumber.TryGetValue(entry.SheetNumber, out outcome) && outcome != null)
                {
                    if (outcome.Warnings == null) outcome.Warnings = new List<string>();
                    for (int w = 0; w < entry.Warnings.Count; w++) outcome.Warnings.Add(entry.Warnings[w]);
                    report.Sheets.Add(outcome);
                }
                else
                {
                    SheetMergeOutcome synthesized = new SheetMergeOutcome();
                    synthesized.SheetNumber = entry.SheetNumber;
                    synthesized.LayoutName = entry.LayoutName;
                    string err;
                    synthesized.Exported = RevitDwgExporter.ValidateDwgFile(entry.SourceDwgPath, out err);
                    if (!synthesized.Exported)
                    {
                        synthesized.Error = "Export failed (see report warnings).";
                    }
                    synthesized.Warnings = new List<string>(entry.Warnings);
                    report.Sheets.Add(synthesized);
                }
            }

            string reportBase = result.Merged
                ? Path.GetFileNameWithoutExtension(request.OutputFilePath)
                : "SheetMerge_export";
            string reportPath = Path.Combine(request.FolderForRun(), NameRules.SanitizeFileName(reportBase) + "_Report.html");
            if (ReportWriter.WriteReport(report, reportPath))
            {
                result.ReportPath = reportPath;
            }
            else
            {
                result.GeneralWarnings.Add("The HTML report could not be written to '" + reportPath + "'.");
            }
            try
            {
                string jsonPath = Path.Combine(workspace, "report.json");
                JsonStore.Save<ExportReport>(jsonPath, report);
            }
            catch { }
        }

        /// <summary>Copies successfully exported temp DWGs to a folder with friendly names. Returns count copied.</summary>
        public static int ExportSeparateDwgs(List<SheetManifestEntry> entries, string folder)
        {
            int copied = 0;
            if (entries == null || string.IsNullOrEmpty(folder)) return 0;
            try { Directory.CreateDirectory(folder); } catch { }
            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                SheetManifestEntry entry = entries[i];
                if (entry == null) continue;
                string err;
                if (string.IsNullOrEmpty(entry.SourceDwgPath) || !RevitDwgExporter.ValidateDwgFile(entry.SourceDwgPath, out err)) continue;
                string label = !string.IsNullOrEmpty(entry.SheetNumber) ? entry.SheetNumber : "Sheet";
                if (!string.IsNullOrEmpty(entry.SheetName)) label = label + " - " + entry.SheetName;
                string baseName = NameRules.SanitizeFileName(label);
                string candidate = baseName + ".dwg";
                int suffix = 2;
                while (usedNames.Contains(candidate) || File.Exists(Path.Combine(folder, candidate)))
                {
                    candidate = baseName + " (" + suffix + ").dwg";
                    suffix++;
                }
                usedNames.Add(candidate);
                try
                {
                    string dest = Path.Combine(folder, candidate);
                    File.Copy(entry.SourceDwgPath, dest, false);
                    copied++;
                }
                catch (Exception ex)
                {
                    Log.Warn("ExportSeparateDwgs: copy failed for " + entry.SheetNumber + ": " + ex.Message);
                }
            }
            return copied;
        }

        public static int CountFailures(ExportRunResult result)
        {
            // Kept simple and allocation-light: failures are entries without a valid temp DWG,
            // unless the merge succeeded (then every merged sheet counts as done).
            if (result == null || result.Entries == null) return 0;
            if (result.Merged && result.MergeResult != null)
            {
                int failed = 0;
                if (result.MergeResult.Sheets != null)
                {
                    for (int i = 0; i < result.MergeResult.Sheets.Count; i++)
                    {
                        SheetMergeOutcome s = result.MergeResult.Sheets[i];
                        if (s != null && !string.IsNullOrEmpty(s.Error)) failed++;
                    }
                }
                return failed;
            }
            int count = 0;
            for (int i = 0; i < result.Entries.Count; i++)
            {
                string err;
                if (result.Entries[i] == null || !RevitDwgExporter.ValidateDwgFile(result.Entries[i].SourceDwgPath, out err)) count++;
            }
            return count;
        }

        public static bool TryDeleteWorkspace(string workspace)
        {
            try
            {
                if (string.IsNullOrEmpty(workspace)) return false;
                string full = Path.GetFullPath(workspace);
                string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SheetMerge"));
                if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)) root += Path.DirectorySeparatorChar;
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
                if (Directory.Exists(full)) Directory.Delete(full, true);
                return !Directory.Exists(full);
            }
            catch (Exception ex)
            {
                Log.Warn("ExportOrchestrator: temp workspace cleanup failed: " + ex.Message);
                return false;
            }
        }

        public static string DescribeOutputMode(OutputMode mode)
        {
            switch (mode)
            {
                case OutputMode.LayoutsOnly: return "Layouts only";
                case OutputMode.ModelSpaceOnly: return "Model Space only";
                default: return "Both (Model Space tiles + named layouts)";
            }
        }

        private void PumpDispatcher()
        {
            // Called on the Revit UI thread between sheet exports so progress repaints and
            // clicks (Cancel) are processed without ever leaving the UI thread for Revit API work.
            try
            {
                if (_dispatcher == null) return;
                if (!_dispatcher.CheckAccess()) return;
                _dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
            }
            catch (Exception ex)
            {
                Log.Warn("ExportOrchestrator: dispatcher pump failed (non-fatal): " + ex.Message);
            }
        }

        private void RaiseStage(RunStage stage, int done, int total)
        {
            Action<RunStage, int, int> handler = StageProgress;
            if (handler == null) return;
            try { handler(stage, done, total); } catch (Exception ex) { Log.Warn("StageProgress handler failed: " + ex.Message); }
        }

        private void RaiseSheetStatus(SheetSelectionInfo sheet, string status)
        {
            Action<SheetRunStatus> handler = SheetStatusChanged;
            if (handler == null || sheet == null) return;
            SheetRunStatus s = new SheetRunStatus();
            s.SheetNumber = sheet.SheetNumber;
            s.SheetName = sheet.SheetName;
            s.Status = status;
            try { handler(s); } catch (Exception ex) { Log.Warn("SheetStatusChanged handler failed: " + ex.Message); }
        }

        private void RaiseMergeLog(string line)
        {
            Action<string> handler = MergeLogLine;
            if (handler == null || line == null) return;
            try { handler(line); } catch { }
        }
    }
}
