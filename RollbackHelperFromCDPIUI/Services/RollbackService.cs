using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using GDPIUI.WizardShared;
using RollbackHelperFromCDPIUI.Models;

namespace RollbackHelperFromCDPIUI.Services
{
    internal sealed class RollbackService
    {
        private const int MaximumBackupEntries = 200000;
        private const long MaximumBackupBytes = 20L * 1024L * 1024L * 1024L;
        private static readonly string StagingRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GDPIUI-Rollback",
            "Staging");
        private readonly GitHubReleaseService releaseService;

        public RollbackService(GitHubReleaseService releaseServiceInstance)
        {
            releaseService = releaseServiceInstance
                ?? throw new ArgumentNullException("releaseServiceInstance");
        }

        internal static string ValidateBackupDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new DirectoryNotFoundException("The .old backup directory is not selected.");
            }
            string backup = NormalizeDirectory(path);
            if (!Directory.Exists(backup)
                || !string.Equals(Path.GetFileName(backup), ".old", StringComparison.OrdinalIgnoreCase)
                || Directory.GetParent(backup) == null)
            {
                throw new DirectoryNotFoundException("The selected .old backup directory does not exist.");
            }
            BackupSnapshot snapshot = InspectBackup(backup);
            if (!Directory.Exists(Path.Combine(backup, "data"))
                && !Directory.Exists(Path.Combine(backup, "chkpreset")))
            {
                throw new InvalidDataException("The .old directory is not recognized as a GoodbyeDPI-UI backup.");
            }
            string contractPath = Path.Combine(backup, GoodbyeDpiRollbackContractFile.FileName);
            if (!snapshot.Files.Any(file => !string.Equals(
                file,
                contractPath,
                StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("The .old backup is empty.");
            }
            return backup;
        }

        internal static string ValidateInstallDirectory(string backupPath, string installPath)
        {
            string backup = ValidateBackupDirectory(backupPath);
            return ValidateInstallDirectoryCore(backup, installPath);
        }

        internal static KeyValuePair<string, string> ValidatePlan(
            string backupPath,
            string installPath)
        {
            string backup;
            try
            {
                backup = ValidateBackupDirectory(backupPath);
            }
            catch (Exception exception)
            {
                throw new RollbackValidationException(
                    RollbackValidationField.Backup,
                    exception);
            }

            string destination;
            try
            {
                destination = ValidateInstallDirectoryCore(backup, installPath);
            }
            catch (Exception exception)
            {
                throw new RollbackValidationException(
                    RollbackValidationField.Destination,
                    exception);
            }
            return new KeyValuePair<string, string>(backup, destination);
        }

        private static string ValidateInstallDirectoryCore(string backup, string installPath)
        {
            if (string.IsNullOrWhiteSpace(installPath))
            {
                throw new DirectoryNotFoundException("The GoodbyeDPI-UI installation directory is empty.");
            }
            string destination = NormalizeDirectory(installPath);
            if (Directory.GetParent(destination) == null)
            {
                throw new InvalidOperationException("A drive root cannot be used as the installation directory.");
            }

            string cdpiDirectory = Directory.GetParent(backup).FullName;
            ValidateDoesNotOverlap(destination, backup, ".old backup");
            ValidateDoesNotOverlap(destination, cdpiDirectory, "CDPIUI installation");
            ValidateExistingDirectoryChain(destination);
            return destination;
        }

        public async Task RunAsync(
            GoodbyeDpiRestoreMode restoreMode,
            LegacyReleaseAsset asset,
            string backupPath,
            string installPath,
            IProgress<RollbackProgress> progress,
            CancellationToken cancellationToken)
        {
            KeyValuePair<string, string> plan = await Task.Run(
                () => ValidatePlan(backupPath, installPath),
                cancellationToken).ConfigureAwait(false);
            string backup = plan.Key;
            string destination = plan.Value;
            bool installMsi = restoreMode == GoodbyeDpiRestoreMode.Msi;
            if (installMsi && asset == null)
            {
                throw new InvalidOperationException("The MSI rollback release is not prepared.");
            }

            string stage = null;
            try
            {
                if (installMsi)
                {
                    stage = CreateSecureStagingDirectory();
                    string installerPath = Path.Combine(stage, "installer.exe");
                    Report(progress, "download", null, 0, false, true);
                    Progress<DownloadProgress> downloadProgress = new Progress<DownloadProgress>(value =>
                    {
                        int percentage = value.TotalBytes <= 0
                            ? 0
                            : (int)Math.Min(55, value.BytesReceived * 55 / value.TotalBytes);
                        Report(
                            progress,
                            "download",
                            value.BytesReceived + " / " + value.TotalBytes,
                            percentage,
                            false,
                            true);
                    });
                    await releaseService.DownloadInstallerAsync(
                        asset,
                        installerPath,
                        downloadProgress,
                        cancellationToken).ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();
                    Report(progress, "verify", asset.Sha256, 58, false, true);
                    GitHubReleaseService.ValidateInstallerIdentity(installerPath);

                    cancellationToken.ThrowIfCancellationRequested();
                    Report(progress, "install", destination, 60, true, false);
                    await Task.Run(
                        () => RunInstaller(installerPath, destination),
                        CancellationToken.None).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                int stopPercentage = installMsi ? 70 : 5;
                int restoreStart = installMsi ? 72 : 10;
                int restoreSpan = installMsi ? 26 : 88;
                Report(progress, "stop", null, stopPercentage, true, false);
                await Task.Run(
                    () => StopServicesAndComponentProcesses(backup, destination),
                    CancellationToken.None).ConfigureAwait(false);

                Report(progress, "restore", backup, restoreStart, false, false);
                Progress<int> restoreProgress = new Progress<int>(percentage =>
                    Report(
                        progress,
                        "restore",
                        backup,
                        restoreStart + (int)Math.Round(percentage * restoreSpan / 100d),
                        false,
                        false));
                await Task.Run(
                    () => RestoreBackup(backup, destination, restoreProgress),
                    CancellationToken.None).ConfigureAwait(false);

                Report(progress, "cleanup", null, 99, true, false);
                FileLogService.Info(
                    "Rollback",
                    "Rollback completed. Mode=" + restoreMode
                    + "; Version=" + (asset == null ? "<portable>" : asset.Version)
                    + "; Backup=" + backup
                    + "; Destination=" + destination);
                Report(progress, "completed", destination, 100, false, false);
            }
            finally
            {
                DeleteStagingDirectory(stage);
            }
        }

        private static void RunInstaller(string installerPath, string destination)
        {
            if (!File.Exists(installerPath))
            {
                throw new FileNotFoundException("The verified GoodbyeDPI-UI installer is missing.", installerPath);
            }
            string arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\""
                + destination + "\"";
            using (Process process = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(installerPath),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                if (process == null)
                {
                    throw new InvalidOperationException("The GoodbyeDPI-UI installer could not be started.");
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        "The GoodbyeDPI-UI installer returned exit code " + process.ExitCode + ".");
                }
            }
            if (!Directory.Exists(destination))
            {
                throw new InvalidOperationException("The GoodbyeDPI-UI installation directory was not created.");
            }
        }

        private static void StopServicesAndComponentProcesses(
            string backup,
            string destination)
        {
            RunScCommand("stop", "WinDivert", new[] { 0, 1060, 1062, 1072 });
            RunScCommand("delete", "WinDivert", new[] { 0, 1060, 1072 });

            int currentProcessId = Process.GetCurrentProcess().Id;
            HashSet<int> stoppedProcessIds = new HashSet<int>();
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    if (process.Id == currentProcessId)
                    {
                        continue;
                    }
                    bool explicitGoodbyeDpi = string.Equals(
                        process.ProcessName,
                        "goodbyeDPI",
                        StringComparison.OrdinalIgnoreCase);
                    string processPath = null;
                    try
                    {
                        processPath = process.MainModule == null
                            ? null
                            : process.MainModule.FileName;
                    }
                    catch
                    {
                    }
                    bool componentPath = IsSameOrDescendant(processPath, backup)
                        || IsSameOrDescendant(processPath, destination);
                    if (!explicitGoodbyeDpi && !componentPath)
                    {
                        continue;
                    }
                    try
                    {
                        process.Kill();
                        stoppedProcessIds.Add(process.Id);
                        process.WaitForExit(10000);
                        FileLogService.Info(
                            "Processes",
                            "Stopped " + process.ProcessName + " (" + process.Id + ") from "
                            + (processPath ?? "<path unavailable>"));
                    }
                    catch (Exception exception)
                    {
                        throw new IOException(
                            "A GoodbyeDPI-UI component process could not be stopped: "
                            + process.ProcessName + " (" + process.Id + ").",
                            exception);
                    }
                }
            }

            foreach (int processId in stoppedProcessIds)
            {
                try
                {
                    using (Process remaining = Process.GetProcessById(processId))
                    {
                        if (!remaining.WaitForExit(1000))
                        {
                            throw new IOException(
                                "A GoodbyeDPI-UI component process is still running: " + processId + ".");
                        }
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        private static void RunScCommand(string action, string serviceName, int[] allowedExitCodes)
        {
            string scPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32",
                "sc.exe");
            using (Process process = Process.Start(new ProcessStartInfo
            {
                FileName = scPath,
                Arguments = action + " " + serviceName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                if (process == null)
                {
                    throw new InvalidOperationException("sc.exe could not be started.");
                }
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(15000))
                {
                    process.Kill();
                    throw new TimeoutException("sc.exe did not finish in time.");
                }
                FileLogService.Info(
                    "WinDivert",
                    "sc " + action + " " + serviceName + " returned " + process.ExitCode
                    + ". Output=" + (output + " " + error).Trim());
                if (!allowedExitCodes.Contains(process.ExitCode))
                {
                    throw new InvalidOperationException(
                        "sc " + action + " " + serviceName
                        + " returned exit code " + process.ExitCode + ".");
                }
            }
        }

        private static void RestoreBackup(
            string backup,
            string destination,
            IProgress<int> progress)
        {
            BackupSnapshot snapshot = InspectBackup(backup);
            string contractPath = Path.Combine(backup, GoodbyeDpiRollbackContractFile.FileName);
            List<string> filesToRestore = snapshot.Files
                .Where(file => !string.Equals(
                    file,
                    contractPath,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (filesToRestore.Count == 0)
            {
                throw new InvalidDataException("The .old backup contains no restorable files.");
            }
            Directory.CreateDirectory(destination);
            foreach (string sourceDirectory in snapshot.Directories
                .OrderBy(path => path.Length))
            {
                string relative = GetRelativePath(backup, sourceDirectory);
                string targetDirectory = GetSafeTargetPath(destination, relative);
                if (File.Exists(targetDirectory))
                {
                    throw new IOException("A file blocks a backup directory: " + targetDirectory);
                }
                EnsureSafeDestinationDirectory(destination, targetDirectory);
            }

            int completed = 0;
            foreach (string sourceFile in filesToRestore)
            {
                string relative = GetRelativePath(backup, sourceFile);
                string targetFile = GetSafeTargetPath(destination, relative);
                if (Directory.Exists(targetFile))
                {
                    throw new IOException("A directory blocks a backup file: " + targetFile);
                }
                EnsureSafeDestinationDirectory(destination, Path.GetDirectoryName(targetFile));
                MoveFileWithVerification(sourceFile, targetFile);
                completed++;
                progress?.Report((int)Math.Min(100L, completed * 100L / filesToRestore.Count));
            }

            if (File.Exists(contractPath))
            {
                File.SetAttributes(contractPath, FileAttributes.Normal);
                File.Delete(contractPath);
            }

            if (Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Any())
            {
                throw new IOException("Some files could not be moved out of the .old backup.");
            }
            Directory.Delete(backup, true);
        }

        private static void MoveFileWithVerification(string sourceFile, string targetFile)
        {
            FileAttributes sourceAttributes = File.GetAttributes(sourceFile);
            if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("A reparse point appeared in the .old backup: " + sourceFile);
            }
            if (File.Exists(targetFile)
                && (File.GetAttributes(targetFile) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Refusing to overwrite a reparse-point file: " + targetFile);
            }

            string temporaryTarget = targetFile + ".gdpiui-rollback-"
                + Guid.NewGuid().ToString("N") + ".tmp";
            string previousTarget = targetFile + ".gdpiui-rollback-original-"
                + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(sourceFile, temporaryTarget, false);
                if (!string.Equals(
                    ComputeSha256(sourceFile),
                    ComputeSha256(temporaryTarget),
                    StringComparison.Ordinal))
                {
                    throw new IOException("A restored file failed verification: " + sourceFile);
                }

                if (File.Exists(targetFile))
                {
                    File.SetAttributes(targetFile, FileAttributes.Normal);
                    try
                    {
                        File.Replace(temporaryTarget, targetFile, null, true);
                    }
                    catch (IOException)
                    {
                        File.Move(targetFile, previousTarget);
                        try
                        {
                            File.Move(temporaryTarget, targetFile);
                        }
                        catch
                        {
                            if (!File.Exists(targetFile) && File.Exists(previousTarget))
                            {
                                File.Move(previousTarget, targetFile);
                            }
                            throw;
                        }
                        if (File.Exists(previousTarget))
                        {
                            File.Delete(previousTarget);
                        }
                    }
                }
                else
                {
                    File.Move(temporaryTarget, targetFile);
                }

                File.SetLastWriteTimeUtc(targetFile, File.GetLastWriteTimeUtc(sourceFile));
                File.SetAttributes(
                    targetFile,
                    sourceAttributes & ~FileAttributes.ReparsePoint & ~FileAttributes.Directory);
                File.SetAttributes(sourceFile, FileAttributes.Normal);
                File.Delete(sourceFile);
            }
            finally
            {
                TryDeleteFile(temporaryTarget);
                if (File.Exists(previousTarget) && File.Exists(targetFile))
                {
                    TryDeleteFile(previousTarget);
                }
            }
        }

        private static BackupSnapshot InspectBackup(string backup)
        {
            if ((File.GetAttributes(backup) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("The .old backup root is a reparse point.");
            }
            BackupSnapshot snapshot = new BackupSnapshot();
            Stack<string> pending = new Stack<string>();
            pending.Push(backup);
            long totalBytes = 0;
            int entryCount = 0;
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    entryCount++;
                    if (entryCount > MaximumBackupEntries)
                    {
                        throw new InvalidDataException("The .old backup contains too many entries.");
                    }
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException("The .old backup contains a reparse point: " + entry);
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        snapshot.Directories.Add(entry);
                        pending.Push(entry);
                    }
                    else
                    {
                        totalBytes = checked(totalBytes + new FileInfo(entry).Length);
                        if (totalBytes > MaximumBackupBytes)
                        {
                            throw new InvalidDataException("The .old backup exceeds the safety size limit.");
                        }
                        snapshot.Files.Add(entry);
                    }
                }
            }
            return snapshot;
        }

        private static string CreateSecureStagingDirectory()
        {
            Directory.CreateDirectory(StagingRoot);
            ValidateExistingDirectoryChain(StagingRoot);
            string stage = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User;
                if (currentUser == null)
                {
                    throw new InvalidOperationException("The current Windows identity is unavailable.");
                }
                DirectorySecurity security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                AddFullControlRule(security, currentUser);
                AddFullControlRule(
                    security,
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
                security.SetOwner(currentUser);
                Directory.SetAccessControl(stage, security);
                if ((File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The rollback staging directory became a reparse point.");
                }
                return stage;
            }
            catch
            {
                DeleteStagingDirectory(stage);
                throw;
            }
        }

        private static void AddFullControlRule(
            DirectorySecurity security,
            SecurityIdentifier identity)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                identity,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        private static void DeleteStagingDirectory(string stage)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(stage) || !Directory.Exists(stage))
                {
                    return;
                }
                string normalizedStage = NormalizeDirectory(stage);
                string normalizedRoot = NormalizeDirectory(StagingRoot);
                if (!IsSameOrDescendant(normalizedStage, normalizedRoot)
                    || string.Equals(normalizedStage, normalizedRoot, StringComparison.OrdinalIgnoreCase)
                    || (File.GetAttributes(normalizedStage) & FileAttributes.ReparsePoint) != 0)
                {
                    FileLogService.Warning("Cleanup", "Refusing to remove unsafe staging path: " + stage);
                    return;
                }
                foreach (string file in Directory.EnumerateFiles(normalizedStage, "*", SearchOption.TopDirectoryOnly))
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException("A reparse point appeared in the staging directory.");
                    }
                    TryDeleteFile(file);
                }
                Directory.Delete(normalizedStage, false);
            }
            catch (Exception exception)
            {
                FileLogService.Warning(
                    "Cleanup",
                    "The rollback staging directory could not be removed: " + exception.Message);
            }
        }

        private static void EnsureSafeDestinationDirectory(string root, string directory)
        {
            string fullDirectory = Path.GetFullPath(directory);
            if (!IsSameOrDescendant(fullDirectory, root))
            {
                throw new InvalidDataException("A restore path escaped the installation directory.");
            }

            ValidateExistingDirectoryChain(fullDirectory);
            Directory.CreateDirectory(fullDirectory);
            ValidateExistingDirectoryChain(fullDirectory);
        }

        private static void ValidateExistingDirectoryChain(string destination)
        {
            string current = Path.GetFullPath(destination);
            while (!string.IsNullOrWhiteSpace(current))
            {
                if (File.Exists(current))
                {
                    throw new IOException("A file blocks the selected installation directory: " + current);
                }
                if (Directory.Exists(current)
                    && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException(
                        "The selected path passes through a reparse point: " + current);
                }
                DirectoryInfo parent = Directory.GetParent(current);
                if (parent == null)
                {
                    break;
                }
                current = parent.FullName;
            }
        }

        private static string GetSafeTargetPath(string root, string relativePath)
        {
            string target = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!IsSameOrDescendant(target, root))
            {
                throw new InvalidDataException("A backup path escaped the installation directory.");
            }
            return target;
        }

        private static string GetRelativePath(string root, string path)
        {
            string prefix = root.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("A backup item escaped the .old directory.");
            }
            return path.Substring(prefix.Length);
        }

        private static void ValidateDoesNotOverlap(
            string first,
            string second,
            string description)
        {
            if (IsSameOrDescendant(first, second) || IsSameOrDescendant(second, first))
            {
                throw new InvalidOperationException(
                    "The installation directory overlaps the " + description + ".");
            }
        }

        private static bool IsSameOrDescendant(string candidate, string parent)
        {
            if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(parent))
            {
                return false;
            }
            string normalizedCandidate = Path.GetFullPath(candidate).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            string normalizedParent = Path.GetFullPath(parent).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (string.Equals(normalizedCandidate, normalizedParent, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return normalizedCandidate.StartsWith(
                normalizedParent + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDirectory(string path)
        {
            return Path.GetFullPath(path).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
        }

        private static string ComputeSha256(string path)
        {
            using (FileStream stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan))
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private static void Report(
            IProgress<RollbackProgress> progress,
            string stage,
            string details,
            int percentage,
            bool indeterminate,
            bool canCancel)
        {
            progress?.Report(new RollbackProgress
            {
                Stage = stage,
                Details = details,
                Percentage = Math.Max(0, Math.Min(100, percentage)),
                IsIndeterminate = indeterminate,
                CanCancel = canCancel
            });
        }

        private sealed class BackupSnapshot
        {
            public BackupSnapshot()
            {
                Directories = new List<string>();
                Files = new List<string>();
            }

            public List<string> Directories { get; private set; }
            public List<string> Files { get; private set; }
        }
    }
}
