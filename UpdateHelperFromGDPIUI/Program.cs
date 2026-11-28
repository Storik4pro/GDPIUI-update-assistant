using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GDPIUI.WizardBootstrap;
using UpdateHelperFromGDPIUI.Services;

namespace UpdateHelperFromGDPIUI
{
    internal static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            EmbeddedAssemblyResolver.Register();
            int finalizationExitCode;
            if (LegacyRemovalService.TryRunScheduledFinalization(
                Environment.GetCommandLineArgs(),
                out finalizationExitCode))
            {
                Environment.ExitCode = finalizationExitCode;
                return;
            }
            RunApplication();
        }

        [System.Runtime.CompilerServices.MethodImpl(
            System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RunApplication()
        {
            FileLogService.Initialize();
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs args)
            {
                FileLogService.Error("UI thread", args.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs args)
            {
                FileLogService.Error(
                    "Unhandled exception",
                    args.ExceptionObject as Exception ??
                    new InvalidOperationException(Convert.ToString(args.ExceptionObject)));
            };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs args)
            {
                FileLogService.Error("Unobserved task", args.Exception);
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new Form1());
            }
            finally
            {
                FileLogService.Info("Application", "Session finished.");
            }
        }
    }
}
