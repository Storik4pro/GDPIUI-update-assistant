using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GDPIUI.WizardBootstrap;
using RollbackHelperFromCDPIUI.Services;

namespace RollbackHelperFromCDPIUI
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            EmbeddedAssemblyResolver.Register();
            if (SelfRelocationService.TryRelocate(Environment.GetCommandLineArgs()))
            {
                return;
            }
            try
            {
                RunApplication();
            }
            finally
            {
                SelfRelocationService.ScheduleCurrentRunnerCleanup(
                    Environment.GetCommandLineArgs());
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(
            System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RunApplication()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            FileLogService.Initialize();
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs args)
            {
                FileLogService.Error("UI thread", args.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs args)
            {
                FileLogService.Error(
                    "Unhandled exception",
                    args.ExceptionObject as Exception
                    ?? new InvalidOperationException(Convert.ToString(args.ExceptionObject)));
            };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs args)
            {
                FileLogService.Error("Unobserved task", args.Exception);
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new RollbackForm(Environment.GetCommandLineArgs()));
            }
            finally
            {
                FileLogService.Info("Application", "Session finished.");
            }
        }
    }
}
