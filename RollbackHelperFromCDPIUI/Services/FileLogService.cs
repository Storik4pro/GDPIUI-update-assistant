using System;
using System.IO;
using System.Reflection;
using GDPIUI.WizardShared;

namespace RollbackHelperFromCDPIUI.Services
{
    internal static class FileLogService
    {
        private static readonly string LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GDPIUI-Rollback");
        public static readonly string LogPath = Path.Combine(LogDirectory, "GDPIUI-Rollback.log");
        private static readonly WizardFileLogger Logger = new WizardFileLogger(LogPath);

        public static void Initialize()
        {
            Logger.Initialize(Assembly.GetExecutingAssembly());
        }

        public static void Info(string area, string message)
        {
            Logger.Info(area, message);
        }

        public static void Warning(string area, string message)
        {
            Logger.Warning(area, message);
        }

        public static void Error(string area, Exception exception)
        {
            Logger.Error(area, exception);
        }
    }
}
