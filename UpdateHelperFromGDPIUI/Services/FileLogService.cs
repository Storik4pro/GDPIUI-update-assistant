using System;
using System.IO;
using System.Reflection;
using GDPIUI.WizardShared;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class FileLogService
    {
        private const string LogFileName = "GDPIUI-Updater.log";
        private static readonly WizardFileLogger Logger = new WizardFileLogger(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, LogFileName));

        public static string LogPath
        {
            get
            {
                return Logger.LogPath;
            }
        }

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

        public static void Error(string area, string message, Exception exception)
        {
            Logger.Error(area, message, exception);
        }
    }
}
