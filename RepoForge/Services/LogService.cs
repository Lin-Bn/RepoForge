using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RepoForge.Services
{
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4,
        Fatal = 5
    }

    public class LogEntry
    {
        public DateTime Timestamp { get; init; } = DateTime.Now;
        public LogLevel Level { get; init; }
        public string Message { get; init; } = string.Empty;

        public override string ToString() => $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level}] {Message}";
    }

    public static class LogService
    {
        public static event Action<LogEntry>? LogAdded;

        private static readonly object _fileLock = new();
        private static StreamWriter? _fileWriter;
        private static bool _fileEnabled = false;

        // 启用文件日志（UTF-8，不带 BOM）
        public static void EnableFileLogging(string filePath, bool append = true)
        {
            try
            {
                lock (_fileLock)
                {
                    _fileWriter?.Dispose();
                    var dir = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    _fileWriter = new StreamWriter(new FileStream(filePath, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                    _fileWriter.AutoFlush = true;
                    _fileEnabled = true;
                }
                Log(LogLevel.Info, $"File logging enabled: {filePath}");
            }
            catch (Exception ex)
            {
                _fileEnabled = false;
                // 尽量不要抛异常，记录到 event
                Log(LogLevel.Error, $"EnableFileLogging failed: {ex.Message}");
            }
        }

        public static void DisableFileLogging()
        {
            lock (_fileLock)
            {
                _fileWriter?.Dispose();
                _fileWriter = null;
                _fileEnabled = false;
            }
            Log(LogLevel.Info, "File logging disabled");
        }

        public static void Log(LogLevel level, string message)
        {
            var entry = new LogEntry { Level = level, Message = message };
            try
            {
                // event callback first (UI subscriber)
                LogAdded?.Invoke(entry);
            }
            catch { /* ignore subscriber errors */ }

            if (_fileEnabled && _fileWriter != null)
            {
                try
                {
                    lock (_fileLock)
                    {
                        _fileWriter.WriteLine(entry.ToString());
                    }
                }
                catch { /* ignore file write errors */ }
            }
        }

        // 兼容旧接口：默认 Info 级别
        public static void Log(string message) => Log(LogLevel.Info, message);

        public static void LogException(string prefix, Exception ex)
        {
            Log(LogLevel.Error, $"{prefix}: {ex.GetType().Name} - {ex.Message}");
            if (ex.InnerException != null) Log(LogLevel.Error, $"Inner: {ex.InnerException.Message}");
        }
    }
}