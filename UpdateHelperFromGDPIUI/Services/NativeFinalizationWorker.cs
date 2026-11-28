using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using GDPIUI.WizardShared;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class NativeFinalizationWorker
    {
        private const string WorkerArgument = "--native-finalize-job";
        private const string JobFileName = "finalization.dat";
        private const string JobHeader = "GDPIUI-NATIVE-FINALIZATION/1";
        private const string RollbackExecutableResource = "GDPIUI.RollbackHelper.exe";
        private const string RollbackConfigResource = "GDPIUI.RollbackHelper.exe.config";
        private const int MaximumJobBytes = 65536;
        private const int MaximumStringBytes = 32768;
        private const int MoveFileDelayUntilReboot = 0x00000004;
        private static readonly object LogSyncRoot = new object();
        private static readonly string WorkerRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GDPIUI-Updater",
            "NativeFinalization");
        private static readonly string FinalizationLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GDPIUI-Updater",
            "GDPIUI-Updater-finalization.log");

        internal static void Schedule(
            string sourceRoot,
            string cdpiInstallationDirectory,
            bool removeLegacyApplication,
            bool createRecoveryBackup)
        {
            if (createRecoveryBackup && !removeLegacyApplication)
            {
                throw new ArgumentException(
                    "A recovery backup can only be created when GoodbyeDPI-UI removal is selected.",
                    "createRecoveryBackup");
            }

            string source = NormalizeDirectory(sourceRoot, "GoodbyeDPI-UI source");
            string cdpiDirectory = NormalizeDirectory(
                cdpiInstallationDirectory,
                "CDPIUI installation");
            ValidateSource(source);
            ValidateCdpiDirectory(cdpiDirectory);
            ValidateDoesNotOverlap(source, cdpiDirectory, "CDPIUI installation");

            string detectedUninstaller = FindUninstaller(source);
            GoodbyeDpiRestoreMode restoreMode = detectedUninstaller == null
                ? GoodbyeDpiRestoreMode.Portable
                : GoodbyeDpiRestoreMode.Msi;
            FinalizationRequest request = new FinalizationRequest
            {
                Source = source,
                CdpiDirectory = cdpiDirectory,
                Uninstaller = removeLegacyApplication ? detectedUninstaller : null,
                ParentProcessId = Process.GetCurrentProcess().Id,
                ParentStartTimeUtcTicks = Process.GetCurrentProcess()
                    .StartTime.ToUniversalTime().Ticks,
                RemoveLegacyApplication = removeLegacyApplication,
                CreateRecoveryBackup = createRecoveryBackup,
                RestoreMode = restoreMode
            };

            string workerDirectory = CreateSecureWorkerDirectory();
            string workerExecutable = Path.Combine(
                workerDirectory,
                "UpdateHelperFromGDPIUI.exe");
            string jobPath = Path.Combine(workerDirectory, JobFileName);
            try
            {
                CopyCurrentExecutable(workerExecutable);
                WriteJob(jobPath, request);
                Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = workerExecutable,
                    Arguments = WorkerArgument + " " + QuoteArgument(jobPath),
                    WorkingDirectory = workerDirectory,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (process == null)
                {
                    throw new InvalidOperationException(
                        "The native GoodbyeDPI-UI finalization worker could not be started.");
                }
                process.Dispose();
            }
            catch
            {
                DeleteWorkerDirectory(workerDirectory);
                throw;
            }

            FileLogService.Info(
                "Finalization",
                "Native elevated finalization worker scheduled after helper exit. Source="
                + source + "; Backup=" + Path.Combine(cdpiDirectory, ".old")
                + "; RestoreMode=" + restoreMode
                + "; RestoreDestination=" + source
                + "; RemoveLegacyApplication=" + removeLegacyApplication
                + "; CreateRecoveryBackup=" + createRecoveryBackup
                + "; Uninstaller=" + (request.Uninstaller ?? "<none>"));
        }

        internal static bool TryRun(string[] arguments, out int exitCode)
        {
            string jobPath;
            if (!TryReadArgument(arguments, WorkerArgument, out jobPath))
            {
                exitCode = 0;
                return false;
            }

            exitCode = 1;
            string currentExecutable = null;
            string workerDirectory = null;
            try
            {
                currentExecutable = Path.GetFullPath(
                    Process.GetCurrentProcess().MainModule.FileName);
                workerDirectory = ValidateWorkerInvocation(currentExecutable, jobPath);
                FinalizationRequest request = ReadJob(jobPath);
                WaitForParent(request);
                ValidateRequest(request);
                WriteFinalizationLog(
                    "INFO",
                    "Native finalization started. Source=" + request.Source
                    + "; CDPIUI=" + request.CdpiDirectory
                    + "; Remove=" + request.RemoveLegacyApplication
                    + "; Backup=" + request.CreateRecoveryBackup + ".");

                if (request.RemoveLegacyApplication)
                {
                    StopService("WinDivert");
                    StopComponentProcesses(request.Source);
                }
                if (request.CreateRecoveryBackup)
                {
                    CreateRecoveryBackup(request);
                }
                else
                {
                    WriteFinalizationLog(
                        "INFO",
                        "Recovery backup was not requested; .old and rollback contract were not created.");
                }
                if (request.RemoveLegacyApplication)
                {
                    DeleteService("WinDivert");
                    RemoveLegacyApplication(request);
                }

                WriteFinalizationLog("INFO", "Native finalization completed successfully.");
                exitCode = 0;
            }
            catch (Exception exception)
            {
                WriteFinalizationLog("ERROR", exception.ToString());
                exitCode = 1;
            }
            finally
            {
                TryDeleteFile(jobPath);
                ScheduleWorkerCleanup(currentExecutable, workerDirectory);
            }
            return true;
        }

        private static void CreateRecoveryBackup(FinalizationRequest request)
        {
            string suffix = Guid.NewGuid().ToString("N");
            string backup = Path.Combine(request.CdpiDirectory, ".old");
            string stage = Path.Combine(
                request.CdpiDirectory,
                ".old.preparing-" + suffix);
            string previous = Path.Combine(
                request.CdpiDirectory,
                ".old.previous-" + suffix);
            bool previousMoved = false;
            try
            {
                if (Directory.Exists(backup)
                    && (File.GetAttributes(backup) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException(
                        "The existing .old directory is a reparse point.");
                }

                CopyDirectoryTree(request.Source, stage);
                WriteEmbeddedResource(
                    RollbackExecutableResource,
                    Path.Combine(stage, "GDPIUI-Rollback.exe"));
                WriteEmbeddedResource(
                    RollbackConfigResource,
                    Path.Combine(stage, "GDPIUI-Rollback.exe.config"));
                string contractPath = Path.Combine(
                    stage,
                    GoodbyeDpiRollbackContractFile.FileName);
                WriteUtf8File(
                    contractPath,
                    GoodbyeDpiRollbackContractFile.Serialize(
                        request.RestoreMode,
                        request.Source));

                if (Directory.Exists(backup))
                {
                    Directory.Move(backup, previous);
                    previousMoved = true;
                }
                try
                {
                    Directory.Move(stage, backup);
                }
                catch
                {
                    if (previousMoved
                        && !Directory.Exists(backup)
                        && Directory.Exists(previous))
                    {
                        Directory.Move(previous, backup);
                    }
                    throw;
                }
                if (Directory.Exists(previous))
                {
                    DeleteDirectoryTree(previous);
                }
                WriteFinalizationLog(
                    "INFO",
                    "Full GoodbyeDPI-UI backup and current rollback assistant created at "
                    + backup + ".");
            }
            catch
            {
                if (Directory.Exists(stage))
                {
                    DeleteDirectoryTree(stage);
                }
                throw;
            }
        }

        private static void CopyDirectoryTree(string source, string destination)
        {
            if (!Directory.Exists(source))
            {
                throw new DirectoryNotFoundException(
                    "The GoodbyeDPI-UI source directory no longer exists.");
            }
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The GoodbyeDPI-UI source directory became a reparse point.");
            }
            Directory.CreateDirectory(destination);
            Stack<string> pending = new Stack<string>();
            pending.Push(source);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                string relativeDirectory = GetRelativePath(source, directory);
                string targetDirectory = relativeDirectory.Length == 0
                    ? destination
                    : Path.Combine(destination, relativeDirectory);
                Directory.CreateDirectory(targetDirectory);
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException(
                            "A reparse point was found in GoodbyeDPI-UI: " + entry);
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }
                    string relativeFile = GetRelativePath(source, entry);
                    string targetFile = Path.Combine(destination, relativeFile);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetFile));
                    File.Copy(entry, targetFile, true);
                    File.SetLastWriteTimeUtc(targetFile, File.GetLastWriteTimeUtc(entry));
                    File.SetAttributes(targetFile, attributes);
                }
            }
        }

        private static void WriteEmbeddedResource(string resourceName, string targetPath)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream input = assembly.GetManifestResourceStream(resourceName))
            {
                if (input == null)
                {
                    throw new InvalidOperationException(
                        "The current rollback assistant is not embedded in UpdateHelper: "
                        + resourceName + ".");
                }
                string temporaryPath = targetPath + ".new-"
                    + Guid.NewGuid().ToString("N");
                try
                {
                    using (FileStream output = new FileStream(
                        temporaryPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None))
                    {
                        input.CopyTo(output);
                        output.Flush(true);
                    }
                    if (File.Exists(targetPath))
                    {
                        File.SetAttributes(targetPath, FileAttributes.Normal);
                        File.Delete(targetPath);
                    }
                    File.Move(temporaryPath, targetPath);
                }
                finally
                {
                    TryDeleteFile(temporaryPath);
                }
            }
        }

        private static void RemoveLegacyApplication(FinalizationRequest request)
        {
            bool canRemoveFiles = string.IsNullOrWhiteSpace(request.Uninstaller);
            if (!canRemoveFiles)
            {
                if (!File.Exists(request.Uninstaller))
                {
                    throw new FileNotFoundException(
                        "The GoodbyeDPI-UI uninstaller disappeared.",
                        request.Uninstaller);
                }
                using (Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = request.Uninstaller,
                    Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                    WorkingDirectory = Path.GetDirectoryName(request.Uninstaller),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    if (process == null)
                    {
                        throw new InvalidOperationException(
                            "The GoodbyeDPI-UI uninstaller could not be started.");
                    }
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                    {
                        throw new InvalidOperationException(
                            "The GoodbyeDPI-UI uninstaller returned exit code "
                            + process.ExitCode + ".");
                    }
                    canRemoveFiles = true;
                }
            }
            if (!canRemoveFiles)
            {
                return;
            }

            for (int attempt = 0; attempt < 30; attempt++)
            {
                if (!Directory.Exists(request.Source))
                {
                    break;
                }
                try
                {
                    DeleteDirectoryTree(request.Source);
                }
                catch (IOException)
                {
                    Thread.Sleep(1000);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(1000);
                }
            }
            if (Directory.Exists(request.Source))
            {
                throw new IOException(
                    "The residual GoodbyeDPI-UI directory could not be removed.");
            }
            WriteFinalizationLog(
                "INFO",
                "GoodbyeDPI-UI was removed, including residual installer files.");
        }

        private static void StopComponentProcesses(string source)
        {
            int currentProcessId = Process.GetCurrentProcess().Id;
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
                    if (!explicitGoodbyeDpi
                        && !IsSameOrDescendant(processPath, source))
                    {
                        continue;
                    }
                    try
                    {
                        process.Kill();
                        if (!process.WaitForExit(10000))
                        {
                            throw new IOException(
                                "A GoodbyeDPI-UI component process is still running: "
                                + process.Id + ".");
                        }
                        WriteFinalizationLog(
                            "INFO",
                            "Stopped component process " + process.ProcessName
                            + " (" + process.Id + ") from "
                            + (processPath ?? "<path unavailable>") + ".");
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
        }

        private static void StopService(string serviceName)
        {
            RunScCommand("stop", serviceName, new[] { 0, 1060, 1062, 1072 });
        }

        private static void DeleteService(string serviceName)
        {
            RunScCommand("delete", serviceName, new[] { 0, 1060, 1072 });
        }

        private static void RunScCommand(
            string action,
            string serviceName,
            int[] allowedExitCodes)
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
                WriteFinalizationLog(
                    "INFO",
                    "sc " + action + " " + serviceName + " returned "
                    + process.ExitCode + ". Output=" + (output + " " + error).Trim());
                if (!allowedExitCodes.Contains(process.ExitCode))
                {
                    throw new InvalidOperationException(
                        "sc " + action + " " + serviceName
                        + " returned exit code " + process.ExitCode + ".");
                }
            }
        }

        private static void ValidateRequest(FinalizationRequest request)
        {
            if (request == null)
            {
                throw new InvalidDataException("The native finalization job is empty.");
            }
            request.Source = NormalizeDirectory(request.Source, "GoodbyeDPI-UI source");
            request.CdpiDirectory = NormalizeDirectory(
                request.CdpiDirectory,
                "CDPIUI installation");
            ValidateSource(request.Source);
            ValidateCdpiDirectory(request.CdpiDirectory);
            ValidateDoesNotOverlap(
                request.Source,
                request.CdpiDirectory,
                "CDPIUI installation");
            if (request.CreateRecoveryBackup && !request.RemoveLegacyApplication)
            {
                throw new InvalidDataException(
                    "The native finalization job requests a backup without removal.");
            }
            if (request.RestoreMode != GoodbyeDpiRestoreMode.Msi
                && request.RestoreMode != GoodbyeDpiRestoreMode.Portable)
            {
                throw new InvalidDataException(
                    "The native finalization job contains an invalid restore mode.");
            }
            if (!string.IsNullOrWhiteSpace(request.Uninstaller))
            {
                request.Uninstaller = Path.GetFullPath(request.Uninstaller);
                if (!request.RemoveLegacyApplication
                    || !IsSameOrDescendant(request.Uninstaller, request.Source)
                    || !string.Equals(
                        Path.GetExtension(request.Uninstaller),
                        ".exe",
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "The GoodbyeDPI-UI uninstaller path is unsafe.");
                }
            }
        }

        private static string ValidateWorkerInvocation(
            string currentExecutable,
            string jobPath)
        {
            string workerDirectory = Path.GetDirectoryName(currentExecutable);
            string normalizedJob = Path.GetFullPath(jobPath);
            if (!string.Equals(
                    Path.GetFileName(normalizedJob),
                    JobFileName,
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    Path.GetDirectoryName(normalizedJob),
                    workerDirectory,
                    StringComparison.OrdinalIgnoreCase)
                || !IsSameOrDescendant(workerDirectory, WorkerRoot))
            {
                throw new InvalidDataException(
                    "The native finalization worker was started from an unsafe location.");
            }
            if (!Directory.Exists(WorkerRoot)
                || (File.GetAttributes(WorkerRoot) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(workerDirectory) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(normalizedJob) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The native finalization worker path contains a reparse point.");
            }
            return workerDirectory;
        }

        private static void WaitForParent(FinalizationRequest request)
        {
            try
            {
                using (Process parent = Process.GetProcessById(request.ParentProcessId))
                {
                    long startTicks = parent.StartTime.ToUniversalTime().Ticks;
                    if (startTicks == request.ParentStartTimeUtcTicks
                        && !parent.WaitForExit(30000))
                    {
                        throw new TimeoutException(
                            "The update helper did not exit before native finalization.");
                    }
                }
            }
            catch (ArgumentException)
            {
            }
        }

        private static string CreateSecureWorkerDirectory()
        {
            EnsureSafeWorkerRoot();
            string directory = Path.Combine(
                WorkerRoot,
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            ProtectDirectory(directory);
            return directory;
        }

        private static void EnsureSafeWorkerRoot()
        {
            string parent = Path.GetDirectoryName(WorkerRoot);
            Directory.CreateDirectory(parent);
            if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0
                || (Directory.Exists(WorkerRoot)
                    && (File.GetAttributes(WorkerRoot) & FileAttributes.ReparsePoint) != 0))
            {
                throw new InvalidOperationException(
                    "The native finalization worker path contains a reparse point.");
            }
            Directory.CreateDirectory(WorkerRoot);
        }

        private static void ProtectDirectory(string directory)
        {
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
            if (user == null)
            {
                throw new InvalidOperationException(
                    "The current Windows identity is unavailable.");
            }
            DirectorySecurity security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(
                user,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            Directory.SetAccessControl(directory, security);
        }

        private static void CopyCurrentExecutable(string targetExecutable)
        {
            string currentExecutable = Path.GetFullPath(
                Process.GetCurrentProcess().MainModule.FileName);
            File.Copy(currentExecutable, targetExecutable, false);
            if (!string.Equals(
                ComputeSha256(currentExecutable),
                ComputeSha256(targetExecutable),
                StringComparison.Ordinal))
            {
                throw new IOException(
                    "The native finalization worker failed its copy verification.");
            }
            string sourceConfig = currentExecutable + ".config";
            if (File.Exists(sourceConfig))
            {
                File.Copy(sourceConfig, targetExecutable + ".config", false);
            }
        }

        private static void WriteJob(string path, FinalizationRequest request)
        {
            using (FileStream stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            using (BinaryWriter writer = new BinaryWriter(
                stream,
                new UTF8Encoding(false, true)))
            {
                WriteString(writer, JobHeader);
                WriteString(writer, request.Source);
                WriteString(writer, request.CdpiDirectory);
                WriteString(writer, request.Uninstaller ?? string.Empty);
                writer.Write(request.ParentProcessId);
                writer.Write(request.ParentStartTimeUtcTicks);
                writer.Write(request.RemoveLegacyApplication);
                writer.Write(request.CreateRecoveryBackup);
                writer.Write((int)request.RestoreMode);
                writer.Flush();
                stream.Flush(true);
            }
        }

        private static FinalizationRequest ReadJob(string path)
        {
            using (FileStream stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read))
            {
                if (stream.Length <= 0 || stream.Length > MaximumJobBytes)
                {
                    throw new InvalidDataException(
                        "The native finalization job has an invalid size.");
                }
                using (BinaryReader reader = new BinaryReader(
                    stream,
                    new UTF8Encoding(false, true)))
                {
                    string header = ReadString(reader);
                    if (!string.Equals(header, JobHeader, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException(
                            "The native finalization job version is not supported.");
                    }
                    FinalizationRequest request = new FinalizationRequest
                    {
                        Source = ReadString(reader),
                        CdpiDirectory = ReadString(reader),
                        Uninstaller = ReadString(reader),
                        ParentProcessId = reader.ReadInt32(),
                        ParentStartTimeUtcTicks = reader.ReadInt64(),
                        RemoveLegacyApplication = reader.ReadBoolean(),
                        CreateRecoveryBackup = reader.ReadBoolean(),
                        RestoreMode = (GoodbyeDpiRestoreMode)reader.ReadInt32()
                    };
                    if (stream.Position != stream.Length)
                    {
                        throw new InvalidDataException(
                            "The native finalization job contains unexpected data.");
                    }
                    return request;
                }
            }
        }

        private static void WriteString(BinaryWriter writer, string value)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(value ?? string.Empty);
            if (bytes.Length > MaximumStringBytes)
            {
                throw new InvalidDataException(
                    "A native finalization job field is too large.");
            }
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        private static string ReadString(BinaryReader reader)
        {
            int length = reader.ReadInt32();
            if (length < 0 || length > MaximumStringBytes)
            {
                throw new InvalidDataException(
                    "A native finalization job field has an invalid size.");
            }
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
            {
                throw new EndOfStreamException(
                    "The native finalization job is incomplete.");
            }
            return new UTF8Encoding(false, true).GetString(bytes);
        }

        private static void WriteUtf8File(string path, string value)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(value);
            using (FileStream stream = new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static string NormalizeDirectory(string path, string description)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException(
                    "The " + description + " directory is empty.",
                    "path");
            }
            return Path.GetFullPath(path).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
        }

        private static void ValidateSource(string source)
        {
            if (!Directory.Exists(source) || Directory.GetParent(source) == null)
            {
                throw new InvalidOperationException(
                    "Refusing to process an invalid source directory.");
            }
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    "Refusing to process a reparse-point source directory.");
            }
            if (!GoodbyeDpiScanner.LooksLikeSource(source))
            {
                throw new InvalidOperationException(
                    "The source directory is not recognized as GoodbyeDPI-UI.");
            }
        }

        private static void ValidateCdpiDirectory(string directory)
        {
            if (!Directory.Exists(directory) || Directory.GetParent(directory) == null)
            {
                throw new InvalidOperationException(
                    "The CDPIUI installation directory is unavailable.");
            }
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    "Refusing to use a reparse-point CDPIUI directory.");
            }
        }

        private static void ValidateDoesNotOverlap(
            string source,
            string candidate,
            string description)
        {
            string normalizedCandidate = Path.GetFullPath(candidate).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (IsSameOrDescendant(normalizedCandidate, source)
                || IsSameOrDescendant(source, normalizedCandidate))
            {
                throw new InvalidOperationException(
                    "Refusing to finalize GoodbyeDPI-UI because the " + description
                    + " overlaps its directory.");
            }
        }

        private static bool IsSameOrDescendant(string candidate, string parent)
        {
            if (string.IsNullOrWhiteSpace(candidate)
                || string.IsNullOrWhiteSpace(parent))
            {
                return false;
            }
            string normalizedCandidate = Path.GetFullPath(candidate).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            string normalizedParent = Path.GetFullPath(parent).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (string.Equals(
                normalizedCandidate,
                normalizedParent,
                StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return normalizedCandidate.StartsWith(
                normalizedParent + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }

        private static string FindUninstaller(string source)
        {
            foreach (string file in Directory.EnumerateFiles(
                source,
                "*.exe",
                SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!(name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("uninst", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                {
                    return Path.GetFullPath(file);
                }
            }
            return null;
        }

        private static string GetRelativePath(string root, string path)
        {
            string normalizedRoot = Path.GetFullPath(root).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            string normalizedPath = Path.GetFullPath(path);
            if (string.Equals(
                normalizedRoot,
                normalizedPath,
                StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            string prefix = normalizedRoot + Path.DirectorySeparatorChar;
            if (!normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A GoodbyeDPI-UI item escaped its source directory.");
            }
            return normalizedPath.Substring(prefix.Length);
        }

        private static void DeleteDirectoryTree(string path)
        {
            if (!Directory.Exists(path))
            {
                return;
            }
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "Refusing to remove a reparse-point directory: " + path);
            }
            Stack<DirectoryTraversalEntry> pending = new Stack<DirectoryTraversalEntry>();
            pending.Push(new DirectoryTraversalEntry(path, false));
            while (pending.Count > 0)
            {
                DirectoryTraversalEntry current = pending.Pop();
                if (current.Visited)
                {
                    Directory.Delete(current.Path, false);
                    continue;
                }

                pending.Push(new DirectoryTraversalEntry(current.Path, true));
                foreach (string entry in Directory.EnumerateFileSystemEntries(current.Path))
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException(
                            "Refusing to remove a reparse point: " + entry);
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(new DirectoryTraversalEntry(entry, false));
                        continue;
                    }
                    File.SetAttributes(entry, FileAttributes.Normal);
                    File.Delete(entry);
                }
            }
        }

        private static void DeleteWorkerDirectory(string path)
        {
            try
            {
                DeleteDirectoryTree(path);
            }
            catch
            {
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private static string ComputeSha256(string path)
        {
            using (SHA256 sha256 = SHA256.Create())
            using (FileStream stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read))
            {
                return BitConverter.ToString(sha256.ComputeHash(stream))
                    .Replace("-", string.Empty);
            }
        }

        private static bool TryReadArgument(
            string[] arguments,
            string name,
            out string value)
        {
            value = null;
            if (arguments == null)
            {
                return false;
            }
            for (int index = 0; index < arguments.Length; index++)
            {
                string argument = arguments[index];
                if (string.Equals(argument, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = index + 1 < arguments.Length
                        ? arguments[index + 1]
                        : string.Empty;
                    return true;
                }
                string prefix = name + "=";
                if (argument != null
                    && argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    value = argument.Substring(prefix.Length);
                    return true;
                }
            }
            return false;
        }

        private static string QuoteArgument(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
        }

        private static void WriteFinalizationLog(string level, string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FinalizationLogPath));
                string line = DateTimeOffset.Now.ToString("O")
                    + " [" + level + "] " + (message ?? string.Empty)
                    + Environment.NewLine;
                lock (LogSyncRoot)
                {
                    File.AppendAllText(
                        FinalizationLogPath,
                        line,
                        new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        private static void ScheduleWorkerCleanup(
            string currentExecutable,
            string workerDirectory)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(currentExecutable)
                    || string.IsNullOrWhiteSpace(workerDirectory))
                {
                    return;
                }
                string config = currentExecutable + ".config";
                TryDeleteFile(config);
                MoveFileEx(
                    currentExecutable,
                    null,
                    MoveFileDelayUntilReboot);
                MoveFileEx(
                    workerDirectory,
                    null,
                    MoveFileDelayUntilReboot);
            }
            catch
            {
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(
            string existingFileName,
            string newFileName,
            int flags);

        private sealed class FinalizationRequest
        {
            public string Source { get; set; }
            public string CdpiDirectory { get; set; }
            public string Uninstaller { get; set; }
            public int ParentProcessId { get; set; }
            public long ParentStartTimeUtcTicks { get; set; }
            public bool RemoveLegacyApplication { get; set; }
            public bool CreateRecoveryBackup { get; set; }
            public GoodbyeDpiRestoreMode RestoreMode { get; set; }
        }

        private sealed class DirectoryTraversalEntry
        {
            public DirectoryTraversalEntry(string path, bool visited)
            {
                Path = path;
                Visited = visited;
            }

            public string Path { get; private set; }
            public bool Visited { get; private set; }
        }
    }
}
