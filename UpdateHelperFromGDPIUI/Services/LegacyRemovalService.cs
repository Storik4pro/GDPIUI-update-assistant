namespace UpdateHelperFromGDPIUI.Services
{
    internal static class LegacyRemovalService
    {
        internal static void ScheduleBackupAndOptionalRemoval(
            string sourceRoot,
            string cdpiInstallationDirectory,
            bool removeLegacyApplication,
            bool createRecoveryBackup)
        {
            NativeFinalizationWorker.Schedule(
                sourceRoot,
                cdpiInstallationDirectory,
                removeLegacyApplication,
                createRecoveryBackup);
        }

        internal static bool TryRunScheduledFinalization(
            string[] arguments,
            out int exitCode)
        {
            return NativeFinalizationWorker.TryRun(arguments, out exitCode);
        }
    }
}
