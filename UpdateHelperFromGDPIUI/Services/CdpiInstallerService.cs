using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class CdpiInstallerService : IDisposable
    {
        private const long MaximumDownloadBytes = 750L * 1024L * 1024L;
        private const long MaximumExtractedBytes = 2L * 1024L * 1024L * 1024L;
        private const int MaximumArchiveEntries = 30000;
        private const string CdpiPipePath =
            @"\\.\pipe\{203ABE1D-01A2-47C0-B33D-8C8F7934CF4F}_CDPIUI";
        private const int ErrorSemTimeout = 121;
        private const int ErrorPipeBusy = 231;
        private static readonly TimeSpan TrayStartupTimeout = TimeSpan.FromSeconds(20);
        private readonly CdpiReleaseService releaseService = new CdpiReleaseService();
        private readonly HttpClient client;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WaitNamedPipe(string namedPipeName, uint timeout);

        public CdpiInstallerService()
        {
            client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 8
            }) { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GDPIUI-Updater/1.0");
        }

        public async Task<CdpiInstallationResult> InstallAndLaunchAsync(
            CdpiInstallationRequest request,
            IProgress<CdpiInstallProgress> progress,
            CancellationToken cancellationToken)
        {
            ValidateRequest(request);
            SystemRequirementsService.EnsureMinimumDiskSpace(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            SystemRequirementsService.EnsureMinimumDiskSpace(
                request.Mode == CdpiInstallationMode.Portable
                    ? request.PortableDestination
                    : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            FileLogService.Info(
                "CDPIUI installer",
                "Installation started. Source=" + request.Source
                + "; Mode=" + request.Mode
                + "; LegacyRoot=" + request.LegacySourceRoot);
            Report(progress, "release", null, 0, null);
            CdpiReleaseAsset asset = await releaseService.GetLatestReleaseAsync(
                request.Source, request.Mode, cancellationToken).ConfigureAwait(false);
            FileLogService.Info(
                "CDPIUI installer",
                "Latest release resolved. Version=" + asset.Version
                + "; Asset=" + asset.FileName
                + "; SHA256=" + asset.Sha256);
            string stagePath = CreateProtectedStageDirectory();
            string partialPath = Path.Combine(stagePath, asset.FileName + ".part");
            string packagePath = Path.Combine(stagePath, asset.FileName);
            try
            {
                await DownloadAsync(asset, partialPath, progress, cancellationToken).ConfigureAwait(false);
                File.Move(partialPath, packagePath);
                Report(progress, "hash", asset.Version, 0, null);
                if (!VerifySha256(packagePath, asset.Sha256))
                {
                    throw new InvalidDataException("The CDPIUI asset SHA-256 does not match the published digest.");
                }
                FileLogService.Info("CDPIUI installer", "Downloaded package integrity check passed.");
                string installationPackagePath = SelectInstallationPackagePath(
                    packagePath, request);

                if (request.Mode == CdpiInstallationMode.Msi)
                {
                    return await InstallMsiAsync(
                        installationPackagePath,
                        asset,
                        request.LaunchArguments,
                        progress).ConfigureAwait(false);
                }
                return await InstallPortableAsync(
                    installationPackagePath,
                    asset,
                    request.PortableDestination,
                    request.LaunchArguments,
                    progress,
                    cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                DeleteKnownFilesAndDirectory(stagePath, partialPath, packagePath);
            }
        }

        private static string SelectInstallationPackagePath(
            string downloadedPackagePath,
            CdpiInstallationRequest request)
        {
#if DEBUG
            if (!string.IsNullOrEmpty(request.DebugPackagePath))
            {
                FileLogService.Info(
                    "CDPIUI installer",
                    "Debug package override selected after validating the real release package. Path="
                    + request.DebugPackagePath);
                return request.DebugPackagePath;
            }
#endif
            return downloadedPackagePath;
        }

        internal static CdpiInstallationMode DetectInstallationMode(string legacySourceRoot)
        {
            if (!string.IsNullOrWhiteSpace(legacySourceRoot) && Directory.Exists(legacySourceRoot))
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(legacySourceRoot, "*.exe", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("uninst", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase))
                        {
                            return CdpiInstallationMode.Msi;
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (IOException)
                {
                }
            }
            return CdpiInstallationMode.Portable;
        }

        internal static string GetDefaultPortableDestination(string legacySourceRoot)
        {
            string source = Path.GetFullPath(legacySourceRoot);
            string parent = Directory.GetParent(source)?.FullName
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string candidate = Path.Combine(parent, "CDPIUI");
            for (int suffix = 2; Directory.Exists(candidate) || File.Exists(candidate); suffix++)
            {
                candidate = Path.Combine(parent, "CDPIUI-Portable-" + suffix.ToString(CultureInfo.InvariantCulture));
            }
            return candidate;
        }

        private static void ValidateRequest(CdpiInstallationRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException("request");
            }
            if (string.IsNullOrWhiteSpace(request.LegacySourceRoot)
                || !Directory.Exists(request.LegacySourceRoot))
            {
                throw new DirectoryNotFoundException("The GoodbyeDPI-UI source directory does not exist.");
            }
            if (!string.IsNullOrWhiteSpace(request.LaunchArguments) &&
                (request.LaunchArguments.Length > 16384 ||
                    !request.LaunchArguments.StartsWith(
                        "--gdpiui-migration=", StringComparison.Ordinal) ||
                    request.LaunchArguments.Any(char.IsWhiteSpace)))
            {
                throw new InvalidDataException("The CDPIUI launch arguments are invalid.");
            }
            if (request.Mode != CdpiInstallationMode.Portable)
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(request.PortableDestination))
            {
                throw new InvalidOperationException("A portable CDPIUI destination is required.");
            }
            string source = AppendDirectorySeparator(Path.GetFullPath(request.LegacySourceRoot));
            string destination = AppendDirectorySeparator(Path.GetFullPath(request.PortableDestination));
            if (destination.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Portable CDPIUI cannot be installed inside the GoodbyeDPI-UI directory.");
            }
            if (File.Exists(request.PortableDestination)
                || (Directory.Exists(request.PortableDestination)
                    && Directory.EnumerateFileSystemEntries(request.PortableDestination).Any()))
            {
                throw new IOException("The portable CDPIUI destination must be empty.");
            }
        }

        private static string AppendDirectorySeparator(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }

        private async Task DownloadAsync(
            CdpiReleaseAsset asset,
            string partialPath,
            IProgress<CdpiInstallProgress> progress,
            CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                asset.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if (!CdpiReleaseService.IsAllowedAssetResponseUri(
                    asset.Source, response.RequestMessage.RequestUri))
                {
                    throw new InvalidDataException("The CDPIUI asset was redirected to an untrusted host.");
                }
                long? totalBytes = response.Content.Headers.ContentLength;
                if (totalBytes.HasValue && (totalBytes.Value <= 0 || totalBytes.Value > MaximumDownloadBytes))
                {
                    throw new InvalidDataException("The CDPIUI release asset size is invalid.");
                }
                using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (FileStream output = new FileStream(
                    partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    await CopyDownloadAsync(input, output, totalBytes, progress, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        private static async Task CopyDownloadAsync(
            Stream input,
            Stream output,
            long? totalBytes,
            IProgress<CdpiInstallProgress> progress,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
            {
                received += read;
                if (received > MaximumDownloadBytes)
                {
                    throw new InvalidDataException("The CDPIUI release asset is unexpectedly large.");
                }
                await output.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                Report(progress, "download", null, received, totalBytes);
            }
            if (received == 0 || (totalBytes.HasValue && received != totalBytes.Value))
            {
                throw new EndOfStreamException("The CDPIUI release download is incomplete.");
            }
        }

        internal static bool VerifySha256(string filePath, string expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(expectedSha256) || expectedSha256.Length != 64)
            {
                return false;
            }
            byte[] hash;
            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha256 = SHA256.Create())
            {
                hash = sha256.ComputeHash(stream);
            }
            string actual = BitConverter.ToString(hash).Replace("-", string.Empty);
            return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<CdpiInstallationResult> InstallMsiAsync(
            string packagePath,
            CdpiReleaseAsset asset,
            string launchArguments,
            IProgress<CdpiInstallProgress> progress)
        {
            Report(progress, "verify-msi", asset.Version, 0, null);
            MsiPackageInspector.Validate(packagePath, asset.Version);
            string quote = ((char)34).ToString();
            string msiexec = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = msiexec,
                Arguments = "/i " + quote + packagePath + quote + " /passive /norestart",
                WorkingDirectory = Path.GetDirectoryName(packagePath),
                UseShellExecute = true,
                Verb = "runas"
            };

            int exitCode = await RunMsiProcessAsync(packagePath, startInfo, progress, asset.Version)
                .ConfigureAwait(false);
            FileLogService.Info(
                "CDPIUI installer",
                "Windows Installer finished. ExitCode="
                + exitCode.ToString(CultureInfo.InvariantCulture));
            bool restartRequired = exitCode == 3010 || exitCode == 1641;
            string installDirectory = MsiPackageInspector.FindInstalledDirectory();
            string executablePath = installDirectory == null
                ? null
                : Path.Combine(installDirectory, "CDPIUI.exe");
            bool launched = false;
            string launchError = null;
            if (!restartRequired)
            {
                Report(progress, "launch", asset.Version, 0, null);
                try
                {
                    launched = await ObserveOrLaunchAsync(
                        executablePath, launchArguments).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    launchError = exception.Message;
                    FileLogService.Error(
                        "CDPIUI activation",
                        "CDPIUI could not be activated after MSI installation.",
                        exception);
                }
            }
            return new CdpiInstallationResult
            {
                Source = asset.Source,
                Mode = asset.Mode,
                Version = asset.Version,
                InstallationDirectory = installDirectory,
                ExecutablePath = executablePath,
                RestartRequired = restartRequired,
                LaunchObserved = launched,
                LaunchError = launchError
            };
        }

        private static async Task<int> RunMsiProcessAsync(
            string packagePath,
            ProcessStartInfo startInfo,
            IProgress<CdpiInstallProgress> progress,
            string version)
        {
            using (FileStream packageLock = new FileStream(
                packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Process process;
                try
                {
                    process = Process.Start(startInfo);
                }
                catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
                {
                    throw new OperationCanceledException("Administrator approval was canceled.", exception);
                }
                if (process == null)
                {
                    throw new InvalidOperationException("Windows Installer could not be started.");
                }
                using (process)
                {
                    Report(progress, "install-msi", version, 0, null);
                    await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
                    int exitCode = process.ExitCode;
                    if (exitCode == 1602)
                    {
                        throw new OperationCanceledException("The CDPIUI installation was canceled.");
                    }
                    if (exitCode != 0 && exitCode != 3010 && exitCode != 1641)
                    {
                        throw new InvalidOperationException(
                            "Windows Installer failed with exit code "
                            + exitCode.ToString(CultureInfo.InvariantCulture) + ".");
                    }
                    return exitCode;
                }
            }
        }

        private static async Task<CdpiInstallationResult> InstallPortableAsync(
            string packagePath,
            CdpiReleaseAsset asset,
            string requestedDestination,
            string launchArguments,
            IProgress<CdpiInstallProgress> progress,
            CancellationToken cancellationToken)
        {
            string destination = Path.GetFullPath(requestedDestination);
            string parent = Directory.GetParent(destination)?.FullName;
            if (string.IsNullOrWhiteSpace(parent))
            {
                throw new InvalidOperationException("The portable destination cannot be a drive root.");
            }
            Directory.CreateDirectory(parent);
            RemoveEmptyDestination(destination);
            string extractPath = destination + ".installing-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(extractPath);
            try
            {
                Report(progress, "extract", asset.Version, 0, null);
                await ExtractZipSafelyAsync(packagePath, extractPath, progress, cancellationToken)
                    .ConfigureAwait(false);
                Report(progress, "catalog", asset.Version, 0, null);
                await PortableCatalogVerifier.VerifyAsync(extractPath, cancellationToken).ConfigureAwait(false);
                if (Directory.Exists(destination) || File.Exists(destination))
                {
                    throw new IOException("The portable destination was created by another process.");
                }
                Directory.Move(extractPath, destination);
                FileLogService.Info(
                    "CDPIUI installer",
                    "Portable package installed. Destination=" + destination);
                string executablePath = Path.Combine(destination, "CDPIUI.exe");
                Report(progress, "launch", asset.Version, 0, null);
                bool launched = false;
                string launchError = null;
                try
                {
                    launched = await ObserveOrLaunchAsync(
                        executablePath, launchArguments).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    launchError = exception.Message;
                    FileLogService.Error(
                        "CDPIUI activation",
                        "CDPIUI could not be activated after portable installation.",
                        exception);
                }
                return new CdpiInstallationResult
                {
                    Source = asset.Source,
                    Mode = asset.Mode,
                    Version = asset.Version,
                    InstallationDirectory = destination,
                    ExecutablePath = executablePath,
                    RestartRequired = false,
                    LaunchObserved = launched,
                    LaunchError = launchError
                };
            }
            finally
            {
                DeleteTemporaryExtraction(extractPath, parent);
            }
        }

        private static void RemoveEmptyDestination(string destination)
        {
            if (!Directory.Exists(destination))
            {
                return;
            }
            if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateFileSystemEntries(destination).Any())
            {
                throw new IOException("The portable destination is not an empty regular directory.");
            }
            Directory.Delete(destination, false);
        }

        private static async Task ExtractZipSafelyAsync(
            string packagePath,
            string extractPath,
            IProgress<CdpiInstallProgress> progress,
            CancellationToken cancellationToken)
        {
            using (FileStream stream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read, false))
            {
                if (archive.Entries.Count == 0 || archive.Entries.Count > MaximumArchiveEntries)
                {
                    throw new InvalidDataException("The portable archive entry count is invalid.");
                }
                long declaredTotal = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entry.Length < 0 || declaredTotal > MaximumExtractedBytes - entry.Length)
                    {
                        throw new InvalidDataException("The portable archive expands beyond the safety limit.");
                    }
                    declaredTotal += entry.Length;
                }

                long extracted = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string targetPath = GetSafeArchiveTarget(extractPath, entry.FullName);
                    bool isDirectory = entry.FullName.EndsWith("/", StringComparison.Ordinal)
                        || entry.FullName.EndsWith(((char)92).ToString(), StringComparison.Ordinal);
                    if (isDirectory)
                    {
                        if (entry.Length != 0)
                        {
                            throw new InvalidDataException("A portable archive directory contains data.");
                        }
                        Directory.CreateDirectory(targetPath);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                    long entryExtracted = 0;
                    using (Stream input = entry.Open())
                    using (FileStream output = new FileStream(
                        targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        byte[] buffer = new byte[81920];
                        int read;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            entryExtracted += read;
                            extracted += read;
                            if (entryExtracted > entry.Length || extracted > MaximumExtractedBytes)
                            {
                                throw new InvalidDataException("The portable archive exceeds the extraction limit.");
                            }
                            await output.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    if (entryExtracted != entry.Length)
                    {
                        throw new EndOfStreamException("A portable archive entry is incomplete.");
                    }
                    Report(progress, "extract", entry.FullName, extracted, declaredTotal);
                }
            }
        }

        private static string GetSafeArchiveTarget(string extractPath, string entryName)
        {
            if (string.IsNullOrWhiteSpace(entryName) || entryName.IndexOf(':') >= 0)
            {
                throw new InvalidDataException("The portable archive contains an invalid path.");
            }
            string normalized = entryName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized)
                || normalized.Split(Path.DirectorySeparatorChar).Any(segment => segment == ".."))
            {
                throw new InvalidDataException("The portable archive contains a path traversal entry.");
            }
            string root = AppendDirectorySeparator(Path.GetFullPath(extractPath));
            string target = Path.GetFullPath(Path.Combine(root, normalized));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The portable archive entry escapes the destination.");
            }
            return target;
        }

        private static void DeleteTemporaryExtraction(string extractPath, string expectedParent)
        {
            try
            {
                string fullPath = Path.GetFullPath(extractPath);
                string parentPrefix = AppendDirectorySeparator(Path.GetFullPath(expectedParent));
                if (Directory.Exists(fullPath)
                    && fullPath.StartsWith(parentPrefix, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(fullPath).Contains(".installing-")
                    && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) == 0)
                {
                    Directory.Delete(fullPath, true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static async Task<bool> ObserveOrLaunchAsync(
            string executablePath,
            string launchArguments)
        {
            if (string.IsNullOrWhiteSpace(launchArguments))
            {
                await Task.Delay(1500).ConfigureAwait(false);
                if (IsCdpiProcessRunning())
                {
                    return true;
                }
            }
            await ActivateAsync(executablePath, launchArguments).ConfigureAwait(false);
            await Task.Delay(750).ConfigureAwait(false);
            return true;
        }

        internal static async Task ActivateAsync(string executablePath, string launchArguments)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            {
                throw new FileNotFoundException(
                    "CDPIUI.exe was not found after installation.", executablePath);
            }
            string installationDirectory = Path.GetDirectoryName(executablePath);
            await EnsureTrayIconReadyAsync(installationDirectory).ConfigureAwait(false);

            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = Path.GetDirectoryName(executablePath),
                Arguments = launchArguments ?? string.Empty,
                UseShellExecute = true
            };
            Process process = Process.Start(startInfo);
            if (process == null)
            {
                throw new InvalidOperationException("CDPIUI could not be started.");
            }
            FileLogService.Info(
                "CDPIUI activation",
                "CDPIUI.exe started after the TrayIcon PIPE became ready. ProcessId="
                + process.Id);
            process.Dispose();
        }

        internal static Task ActivateAsync(
            CdpiInstallationResult installationResult,
            string launchArguments)
        {
            if (installationResult == null)
            {
                throw new ArgumentNullException("installationResult");
            }
            if ((string.IsNullOrWhiteSpace(installationResult.ExecutablePath) ||
                    !File.Exists(installationResult.ExecutablePath)) &&
                installationResult.Mode == CdpiInstallationMode.Msi)
            {
                string installDirectory = MsiPackageInspector.FindInstalledDirectory();
                installationResult.InstallationDirectory = installDirectory;
                installationResult.ExecutablePath = string.IsNullOrWhiteSpace(installDirectory)
                    ? null
                    : Path.Combine(installDirectory, "CDPIUI.exe");
            }
            return ActivateAsync(installationResult.ExecutablePath, launchArguments);
        }

        private static async Task EnsureTrayIconReadyAsync(string installationDirectory)
        {
            if (IsCdpiPipeReady())
            {
                FileLogService.Info(
                    "CDPIUI activation",
                    "The CDPIUI TrayIcon PIPE is already available.");
                return;
            }

            string trayExecutablePath = Path.Combine(
                installationDirectory ?? string.Empty,
                "CDPIUI_TrayIcon.exe");
            if (!File.Exists(trayExecutablePath))
            {
                throw new FileNotFoundException(
                    "CDPIUI_TrayIcon.exe was not found after installation.",
                    trayExecutablePath);
            }

            Process startedProcess = null;
            try
            {
                if (IsProcessRunning("CDPIUI_TrayIcon"))
                {
                    FileLogService.Info(
                        "CDPIUI activation",
                        "CDPIUI_TrayIcon is already running; waiting for its PIPE.");
                }
                else
                {
                    ProcessStartInfo trayStartInfo = new ProcessStartInfo
                    {
                        FileName = trayExecutablePath,
                        WorkingDirectory = installationDirectory,
                        Arguments = string.Empty,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    try
                    {
                        startedProcess = Process.Start(trayStartInfo);
                    }
                    catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
                    {
                        throw new OperationCanceledException(
                            "Administrator approval for CDPIUI_TrayIcon was canceled.",
                            exception);
                    }
                    if (startedProcess == null)
                    {
                        throw new InvalidOperationException(
                            "CDPIUI_TrayIcon could not be started.");
                    }
                    FileLogService.Info(
                        "CDPIUI activation",
                        "Elevated CDPIUI_TrayIcon started without UI or migration arguments. ProcessId="
                        + startedProcess.Id);
                }

                Stopwatch stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < TrayStartupTimeout)
                {
                    if (IsCdpiPipeReady())
                    {
                        FileLogService.Info(
                            "CDPIUI activation",
                            "The CDPIUI TrayIcon PIPE is ready after "
                            + stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)
                            + " ms.");
                        return;
                    }
                    if (startedProcess != null && startedProcess.HasExited)
                    {
                        throw new InvalidOperationException(
                            "CDPIUI_TrayIcon exited before its PIPE became ready. Exit code "
                            + startedProcess.ExitCode.ToString(CultureInfo.InvariantCulture) + ".");
                    }
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
            finally
            {
                startedProcess?.Dispose();
            }

            throw new TimeoutException(
                "CDPIUI_TrayIcon did not create its PIPE within 20 seconds.");
        }

        private static bool IsCdpiPipeReady()
        {
            if (WaitNamedPipe(CdpiPipePath, 0))
            {
                return true;
            }

            int error = Marshal.GetLastWin32Error();
            // The only server instance can be busy with an existing CDPIUI client.
            // That still proves that TrayIcon created and owns the expected PIPE.
            return error == ErrorSemTimeout || error == ErrorPipeBusy;
        }

        private static bool IsProcessRunning(string processName)
        {
            Process[] processes = Process.GetProcessesByName(processName);
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }
        }

        private static bool IsCdpiProcessRunning()
        {
            foreach (string processName in new[] { "CDPIUI", "CDPIUI_TrayIcon" })
            {
                Process[] processes = Process.GetProcessesByName(processName);
                try
                {
                    if (processes.Length > 0)
                    {
                        return true;
                    }
                }
                finally
                {
                    foreach (Process process in processes)
                    {
                        process.Dispose();
                    }
                }
            }
            return false;
        }

        private static string CreateProtectedStageDirectory()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GDPIUI-Updater", "CDPIUI");
            Directory.CreateDirectory(root);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The CDPIUI staging root is a reparse point.");
            }
            string stagePath = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagePath);
            try
            {
                if ((File.GetAttributes(stagePath) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The CDPIUI staging directory is a reparse point.");
                }
                SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User;
                if (currentUser == null)
                {
                    throw new InvalidOperationException("The current Windows identity is unavailable.");
                }
                DirectorySecurity security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                AddFullControlRule(security, currentUser);
                AddFullControlRule(
                    security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
                security.SetOwner(currentUser);
                Directory.SetAccessControl(stagePath, security);
                return stagePath;
            }
            catch
            {
                DeleteKnownFilesAndDirectory(stagePath);
                throw;
            }
        }

        private static void AddFullControlRule(DirectorySecurity security, SecurityIdentifier identity)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                identity,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        private static void Report(
            IProgress<CdpiInstallProgress> progress,
            string stage,
            string details,
            long bytesReceived,
            long? totalBytes)
        {
            progress?.Report(new CdpiInstallProgress
            {
                Stage = stage,
                Details = details,
                BytesReceived = bytesReceived,
                TotalBytes = totalBytes
            });
        }

        private static void DeleteKnownFilesAndDirectory(string stagePath, params string[] files)
        {
            foreach (string file in files)
            {
                try
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try
            {
                if (Directory.Exists(stagePath)
                    && (File.GetAttributes(stagePath) & FileAttributes.ReparsePoint) == 0)
                {
                    Directory.Delete(stagePath, false);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            client.Dispose();
            releaseService.Dispose();
        }
    }
}
