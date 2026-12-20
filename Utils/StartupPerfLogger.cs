using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ImageColorChanger.Utils
{
    /// <summary>
    /// DEBUG启动、远程配置及升级日志；发布构建不写调试日志。
    /// </summary>
    public static class StartupPerfLogger
    {
        private static readonly object Gate = new();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        // 正常流程的逐步计时只在显式诊断时开启；错误日志不受此开关影响。
        public static bool VerboseEnabled => Environment.GetEnvironmentVariable("CANVAS_VERBOSE_LOGS") == "1";
        public static string LogFilePath
        {
            get
            {
#if DEBUG
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Logs", "debug.log");
#else
                return string.Empty;
#endif
            }
        }

        [Conditional("DEBUG")]
        public static void Initialize(string phase, string detail = null)
        {
            Write(phase, $"Version={Services.UpdateService.GetCurrentVersion()}; PID={Environment.ProcessId}; {detail}");
        }

        [Conditional("DEBUG")]
        public static void Mark(string phase, string detail = null)
        {
            if (VerboseEnabled) Write(phase, detail);
        }

        private static void Write(string phase, string detail)
        {
#if DEBUG
            string line = $"{DateTimeOffset.Now:O} +{Clock.ElapsedMilliseconds}ms [T{Environment.CurrentManagedThreadId}] {phase} {Sanitize(detail ?? "")}";
            Debug.WriteLine(line);
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogFilePath));
                    if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024)
                        File.Move(LogFilePath, LogFilePath + ".1", overwrite: true);
                    File.AppendAllText(LogFilePath, line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch (Exception) { /* Diagnostics must never block startup or a download. */ }
#endif
        }

        [Conditional("DEBUG")]
        public static void Error(string phase, Exception exception)
        {
            if (exception != null) Write(phase, exception.ToString());
        }

        private static string Sanitize(string text) => Regex.Replace(text, @"https?://[^\s""'<>]+", match =>
            Uri.TryCreate(match.Value, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Path) + (string.IsNullOrEmpty(uri.Query) ? "" : "?[redacted]") : "[url redacted]");
    }
}
