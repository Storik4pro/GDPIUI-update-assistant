using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace GDPIUI.WizardShared
{
    public sealed class WizardFileLogger
    {
        private readonly object _syncRoot = new object();

        public WizardFileLogger(string logPath)
        {
            if (string.IsNullOrWhiteSpace(logPath))
            {
                throw new ArgumentException("A log path is required.", nameof(logPath));
            }
            LogPath = Path.GetFullPath(logPath);
        }

        public string LogPath { get; private set; }

        public void Initialize(Assembly applicationAssembly)
        {
            Version version = applicationAssembly == null
                ? null
                : applicationAssembly.GetName().Version;
            Info(
                "Application",
                "Session started. Version=" + (version == null ? "unknown" : version.ToString())
                + "; ProcessId=" + System.Diagnostics.Process.GetCurrentProcess().Id
                + "; OS=" + Environment.OSVersion
                + "; CLR=" + Environment.Version);
        }

        public void Info(string area, string message)
        {
            Write("INFO", area, message);
        }

        public void Warning(string area, string message)
        {
            Write("WARN", area, message);
        }

        public void Error(string area, Exception exception)
        {
            Write("ERROR", area, exception == null ? "Unknown error." : exception.ToString());
        }

        public void Error(string area, string message, Exception exception)
        {
            Write(
                "ERROR",
                area,
                (message ?? string.Empty)
                + (exception == null ? string.Empty : Environment.NewLine + exception));
        }

        private void Write(string level, string area, string message)
        {
            try
            {
                string directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                string line = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz")
                    + " [" + level + "]"
                    + " [" + (area ?? "General") + "] "
                    + (message ?? string.Empty)
                    + Environment.NewLine;
                byte[] bytes = new UTF8Encoding(false).GetBytes(line);
                lock (_syncRoot)
                {
                    using (FileStream stream = new FileStream(
                        LogPath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite))
                    {
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                }
            }
            catch
            {
                // Logging must never prevent migration or recovery.
            }
        }
    }
}
