using System;
using System.IO;
using System.Text;

namespace SheetMerge.Core
{
    /// <summary>
    /// Thread-safe, never-throwing file logger. Every write is flushed immediately so a log
    /// line written just before a problem is never lost. Used by both the Revit add-in and
    /// the AutoCAD merge plug-in.
    /// </summary>
    public class FileLogger
    {
        private readonly object _gate = new object();
        private readonly string _logDirectory;

        public FileLogger(string logDirectory)
        {
            _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
                ? Path.Combine(Path.GetTempPath(), "SheetMerge", "logs")
                : logDirectory;
            try { Directory.CreateDirectory(_logDirectory); } catch { /* logging must never break the host */ }
        }

        public string CurrentLogFilePath
        {
            get
            {
                return Path.Combine(_logDirectory, "SheetMerge-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
            }
        }

        public void Info(string message) { Write("INFO", message, null); }
        public void Warn(string message) { Write("WARN", message, null); }
        public void Error(string message) { Write("ERROR", message, null); }
        public void Error(string message, Exception ex) { Write("ERROR", message, ex); }

        private void Write(string level, string message, Exception ex)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + (message ?? string.Empty);
                if (ex != null) line += Environment.NewLine + ex.ToString();
                line += Environment.NewLine;
                lock (_gate)
                {
                    File.AppendAllText(CurrentLogFilePath, line, Encoding.UTF8);
                }
            }
            catch
            {
                // Deliberately swallowed: logging is a diagnostic aid, never a failure source.
            }
        }
    }

    /// <summary>Process-wide logger handle. One initialisation per process; safe to call before init (no-op).</summary>
    public static class Log
    {
        private static FileLogger _instance;
        private static readonly object Gate = new object();

        public static void Init(string logDirectory)
        {
            lock (Gate)
            {
                if (_instance == null) _instance = new FileLogger(logDirectory);
            }
        }

        public static FileLogger Instance
        {
            get
            {
                lock (Gate)
                {
                    if (_instance == null)
                    {
                        _instance = new FileLogger(Path.Combine(Path.GetTempPath(), "SheetMerge", "logs"));
                    }
                    return _instance;
                }
            }
        }

        public static void Info(string message) { Instance.Info(message); }
        public static void Warn(string message) { Instance.Warn(message); }
        public static void Error(string message) { Instance.Error(message); }
        public static void Error(string message, Exception ex) { Instance.Error(message, ex); }
    }
}
