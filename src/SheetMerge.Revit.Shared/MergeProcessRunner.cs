using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    public class MergeProcessResult
    {
        public bool Started;
        public bool TimedOut;
        public bool Cancelled;
        public int ExitCode;
        public double ElapsedSeconds;
        public string LogTail;
        public string Error;

        public MergeProcessResult()
        {
            ExitCode = -1;
            LogTail = string.Empty;
            Error = string.Empty;
        }
    }

    /// <summary>
    /// Runs accoreconsole.exe (AutoCAD core console) as a separate process. This isolation is
    /// deliberate crash protection: if AutoCAD's merge plug-in faults, only that child process
    /// dies — Revit is never taken down by the merge stage. The runner only waits and reads
    /// files; it never touches the Revit API, so it is safe to await from any thread.
    /// </summary>
    public static class MergeProcessRunner
    {
        public static async Task<MergeProcessResult> RunMergeAsync(
            string consolePath,
            string pluginDllPath,
            string manifestPath,
            string hostDwgPath,
            string workFolder,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            Action<string> logLine)
        {
            MergeProcessResult result = new MergeProcessResult();
            Stopwatch stopwatch = Stopwatch.StartNew();
            Process process = null;

            try
            {
                if (string.IsNullOrEmpty(consolePath) || !File.Exists(consolePath))
                {
                    result.Error = "AutoCAD core console was not found at '" + consolePath + "'.";
                    return result;
                }
                if (string.IsNullOrEmpty(pluginDllPath) || !File.Exists(pluginDllPath))
                {
                    result.Error = "The SheetMerge AutoCAD merge plug-in was not found at '" + pluginDllPath + "'. Reinstall SheetMerge.";
                    return result;
                }
                if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath))
                {
                    result.Error = "The merge manifest was not found at '" + manifestPath + "'.";
                    return result;
                }
                if (string.IsNullOrEmpty(workFolder)) workFolder = Path.GetTempPath();
                Directory.CreateDirectory(workFolder);

                string scriptPath = Path.Combine(workFolder, "sheetmerge.scr");
                WriteScript(scriptPath, pluginDllPath, manifestPath);

                string consoleLogPath = Path.Combine(workFolder, "accoreconsole.log");
                StringBuilder captured = new StringBuilder();
                object captureGate = new object();

                ProcessStartInfo startInfo = new ProcessStartInfo();
                startInfo.FileName = consolePath;
                StringBuilder args = new StringBuilder();
                if (!string.IsNullOrEmpty(hostDwgPath) && File.Exists(hostDwgPath))
                {
                    args.Append("/i ").Append(Quote(hostDwgPath)).Append(' ');
                }
                args.Append("/s ").Append(Quote(scriptPath));
                startInfo.Arguments = args.ToString();
                startInfo.UseShellExecute = false;
                startInfo.CreateNoWindow = true;
                startInfo.RedirectStandardOutput = true;
                startInfo.RedirectStandardError = true;
                startInfo.RedirectStandardInput = true;
                startInfo.WorkingDirectory = workFolder;
                try { startInfo.EnvironmentVariables["SHEETMERGE_MANIFEST"] = manifestPath; } catch { }

                process = new Process();
                process.StartInfo = startInfo;
                process.OutputDataReceived += delegate (object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (captureGate) { captured.AppendLine(e.Data); }
                    try { if (logLine != null) logLine(e.Data); } catch { }
                };
                process.ErrorDataReceived += delegate (object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (captureGate) { captured.AppendLine(e.Data); }
                    try { if (logLine != null) logLine(e.Data); } catch { }
                };

                process.Start();
                result.Started = true;
                try { process.BeginOutputReadLine(); } catch { }
                try { process.BeginErrorReadLine(); } catch { }
                Log.Info("MergeProcessRunner: started " + consolePath + " (pid " + process.Id + ")");

                // Poll-wait: works identically on .NET Framework 4.8 and .NET 8/10 and gives
                // a cooperative response to cancellation and timeout.
                while (true)
                {
                    if (cancellationToken != null && cancellationToken.IsCancellationRequested)
                    {
                        result.Cancelled = true;
                        KillProcessTree(process);
                        break;
                    }
                    if (stopwatch.Elapsed > timeout)
                    {
                        result.TimedOut = true;
                        KillProcessTree(process);
                        break;
                    }
                    bool exited;
                    try { exited = process.HasExited; }
                    catch { exited = true; }
                    if (exited) break;
                    await Task.Delay(250).ConfigureAwait(false);
                }

                try { process.WaitForExit(5000); } catch { }
                try { result.ExitCode = process.ExitCode; } catch { result.ExitCode = -1; }

                lock (captureGate) { result.LogTail = Tail(captured.ToString(), 12000); }
                try { File.WriteAllText(consoleLogPath, result.LogTail, Encoding.UTF8); } catch { }

                if (result.TimedOut) result.Error = "The AutoCAD merge did not finish within " + timeout.TotalMinutes.ToString("0") + " minutes and was stopped.";
                else if (result.Cancelled) result.Error = "The AutoCAD merge was cancelled.";
                else if (result.ExitCode != 0 && !MergeResultExists(manifestPath)) result.Error = "AutoCAD core console exited with code " + result.ExitCode + ". See the merge log in the report folder.";
                Log.Info("MergeProcessRunner: finished exit=" + result.ExitCode + " elapsed=" + stopwatch.Elapsed.TotalSeconds.ToString("0.0") + "s");
                return result;
            }
            catch (Exception ex)
            {
                Log.Error("MergeProcessRunner: merge process failed.", ex);
                result.Error = "The AutoCAD merge could not be started: " + ex.Message;
                return result;
            }
            finally
            {
                stopwatch.Stop();
                result.ElapsedSeconds = stopwatch.Elapsed.TotalSeconds;
                if (process != null)
                {
                    try { process.Dispose(); } catch { }
                }
            }
        }

        /// <summary>Result file written by the AutoCAD plug-in next to the manifest.</summary>
        public static string ResultPathForManifest(string manifestPath)
        {
            if (string.IsNullOrEmpty(manifestPath)) return null;
            string dir = Path.GetDirectoryName(manifestPath);
            return string.IsNullOrEmpty(dir) ? "merge-result.json" : Path.Combine(dir, "merge-result.json");
        }

        public static MergeResult ReadResult(string manifestPath)
        {
            string resultPath = ResultPathForManifest(manifestPath);
            if (string.IsNullOrEmpty(resultPath)) return null;
            return JsonStore.Load<MergeResult>(resultPath, delegate { return null; });
        }

        private static bool MergeResultExists(string manifestPath)
        {
            string p = ResultPathForManifest(manifestPath);
            return !string.IsNullOrEmpty(p) && File.Exists(p);
        }

        private static void WriteScript(string scriptPath, string pluginDllPath, string manifestPath)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("(setvar \"SECURELOAD\" 0)").Append(Environment.NewLine);
            sb.Append("(setenv \"SHEETMERGE_MANIFEST\" \"").Append(EscapeForLisp(manifestPath)).Append("\")").Append(Environment.NewLine);
            sb.Append("NETLOAD").Append(Environment.NewLine);
            sb.Append(pluginDllPath).Append(Environment.NewLine);
            sb.Append("SHEETMERGE_MERGE").Append(Environment.NewLine);
            File.WriteAllText(scriptPath, sb.ToString(), Encoding.ASCII);
        }

        private static string EscapeForLisp(string path)
        {
            return (path ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string Quote(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
        }

        private static string Tail(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.Length <= maxChars) return text;
            return text.Substring(text.Length - maxChars);
        }

        private static void KillProcessTree(Process process)
        {
            if (process == null) return;
            try
            {
                int pid = process.Id;
                try { process.Kill(); } catch { }
                // Best effort: terminate the whole tree (accoreconsole spawns helpers).
                try
                {
                    ProcessStartInfo killInfo = new ProcessStartInfo();
                    killInfo.FileName = "taskkill.exe";
                    killInfo.Arguments = "/PID " + pid + " /T /F";
                    killInfo.UseShellExecute = false;
                    killInfo.CreateNoWindow = true;
                    Process killer = Process.Start(killInfo);
                    if (killer != null)
                    {
                        killer.WaitForExit(5000);
                        killer.Dispose();
                    }
                }
                catch { }
            }
            catch { }
        }
    }
}
