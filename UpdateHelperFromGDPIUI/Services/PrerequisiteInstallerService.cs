using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class PrerequisiteInstallerService : IDisposable
    {
        private const long MaximumInstallerBytes = 300L * 1024L * 1024L;
        private static readonly Uri DotNetFramework472InstallerUri = new Uri(
            "https://go.microsoft.com/fwlink/?LinkID=863265");
        private readonly DotNetReleaseMetadataService metadataService;
        private readonly SystemRequirementsService requirementsService;
        private readonly HttpClient client;

        public PrerequisiteInstallerService(SystemRequirementsService requirementsService)
        {
            this.requirementsService = requirementsService ?? throw new ArgumentNullException("requirementsService");
            metadataService = new DotNetReleaseMetadataService();
            client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GDPIUI-Updater/1.0");
        }

        public async Task<PrerequisiteInstallationResult> InstallDotNet8DesktopRuntimeAsync(
            string runtimeIdentifier,
            IProgress<PrerequisiteProgress> progress,
            CancellationToken cancellationToken)
        {
            Report(progress, "metadata", null, 0, null);
            RuntimeInstallerAsset asset = await metadataService.GetLatestDesktopRuntimeAsync(
                runtimeIdentifier, cancellationToken).ConfigureAwait(false);
            string stagePath = CreateProtectedStageDirectory();
            string partialPath = Path.Combine(stagePath, asset.FileName + ".part");
            string installerPath = Path.Combine(stagePath, asset.FileName);

            try
            {
                await DownloadInstallerAsync(asset, partialPath, "download", progress, cancellationToken).ConfigureAwait(false);
                File.Move(partialPath, installerPath);
                Report(progress, "verify", asset.ReleaseVersion, 0, null);
                VerifyAndLaunchInstaller(
                    installerPath,
                    asset.Sha512,
                    "/install /quiet /norestart",
                    out Process process,
                    out FileStream installerLock);
                int exitCode;
                try
                {
                    Report(progress, "install", asset.ReleaseVersion, 0, null);
                    await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
                    exitCode = process.ExitCode;
                }
                finally
                {
                    installerLock.Dispose();
                    process.Dispose();
                }
                return ValidateInstallation(exitCode, asset.ReleaseVersion, progress);
            }
            finally
            {
                DeleteStageFiles(stagePath, partialPath, installerPath);
            }
        }

        public async Task<PrerequisiteInstallationResult> InstallDotNetFramework472Async(
            IProgress<PrerequisiteProgress> progress,
            CancellationToken cancellationToken)
        {
            RuntimeInstallerAsset asset = new RuntimeInstallerAsset
            {
                ReleaseVersion = "4.7.2",
                RuntimeIdentifier = "win",
                FileName = "NDP472-KB4054530-x86-x64-AllOS-ENU.exe",
                DownloadUri = DotNetFramework472InstallerUri,
                Sha512 = null
            };
            string stagePath = CreateProtectedStageDirectory();
            string partialPath = Path.Combine(stagePath, asset.FileName + ".part");
            string installerPath = Path.Combine(stagePath, asset.FileName);
            try
            {
                Report(progress, "framework-metadata", asset.ReleaseVersion, 0, null);
                await DownloadInstallerAsync(
                    asset,
                    partialPath,
                    "framework-download",
                    progress,
                    cancellationToken).ConfigureAwait(false);
                File.Move(partialPath, installerPath);
                Report(progress, "framework-verify", asset.ReleaseVersion, 0, null);
                VerifyAndLaunchInstaller(
                    installerPath,
                    null,
                    "/q /norestart /ChainingPackage GDPIUI-Updater",
                    out Process process,
                    out FileStream installerLock);
                int exitCode;
                try
                {
                    Report(progress, "framework-install", asset.ReleaseVersion, 0, null);
                    await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
                    exitCode = process.ExitCode;
                }
                finally
                {
                    installerLock.Dispose();
                    process.Dispose();
                }
                return ValidateFrameworkInstallation(exitCode, asset.ReleaseVersion, progress);
            }
            finally
            {
                DeleteStageFiles(stagePath, partialPath, installerPath);
            }
        }

        private async Task DownloadInstallerAsync(
            RuntimeInstallerAsset asset,
            string partialPath,
            string progressStage,
            IProgress<PrerequisiteProgress> progress,
            CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                asset.DownloadUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                Uri finalUri = response.RequestMessage.RequestUri;
                if (!DotNetReleaseMetadataService.IsAllowedMicrosoftDownloadUri(finalUri))
                {
                    throw new InvalidDataException("The installer request was redirected to an untrusted host.");
                }
                if (!string.Equals(
                    Path.GetFileName(finalUri.AbsolutePath),
                    asset.FileName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The Microsoft installer redirect returned an unexpected file.");
                }

                long? totalBytes = response.Content.Headers.ContentLength;
                if (totalBytes.HasValue && (totalBytes.Value <= 0 || totalBytes.Value > MaximumInstallerBytes))
                {
                    throw new InvalidDataException("The .NET installer size is invalid.");
                }

                using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (FileStream output = new FileStream(
                    partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    await CopyInstallerAsync(input, output, totalBytes, progressStage, progress, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        private static async Task CopyInstallerAsync(
            Stream input,
            Stream output,
            long? totalBytes,
            string progressStage,
            IProgress<PrerequisiteProgress> progress,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
            {
                received += read;
                if (received > MaximumInstallerBytes)
                {
                    throw new InvalidDataException("The .NET installer is unexpectedly large.");
                }
                await output.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                Report(progress, progressStage, null, received, totalBytes);
            }

            if (received == 0 || (totalBytes.HasValue && received != totalBytes.Value))
            {
                throw new EndOfStreamException("The .NET installer download is incomplete.");
            }
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static string CreateProtectedStageDirectory()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GDPIUI-Updater",
                "Prerequisites");
            Directory.CreateDirectory(root);
            string stagePath = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagePath);
            try
            {
            if ((File.GetAttributes(stagePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The prerequisite staging directory is a reparse point.");
            }

            SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser == null)
            {
                throw new InvalidOperationException("The current Windows identity is unavailable.");
            }
            SecurityIdentifier localSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            DirectorySecurity security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            AddFullControlRule(security, currentUser);
            AddFullControlRule(security, localSystem);
            security.SetOwner(currentUser);
            Directory.SetAccessControl(stagePath, security);
            if ((File.GetAttributes(stagePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The protected staging directory became a reparse point.");
            }
            return stagePath;
            }
            catch
            {
                DeleteStageFiles(stagePath);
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

        private static void VerifyAndLaunchInstaller(
            string installerPath,
            string expectedSha512,
            string arguments,
            out Process process,
            out FileStream installerLock)
        {
            process = null;
            installerLock = new FileStream(
                installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (!string.IsNullOrWhiteSpace(expectedSha512)
                    && !VerifySha512(installerLock, expectedSha512))
                {
                    throw new InvalidDataException("The .NET installer SHA-512 hash does not match Microsoft metadata.");
                }
                AuthenticodeVerifier.VerifyMicrosoftSignedFile(installerPath);

                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = installerPath,
                    Arguments = arguments,
                    WorkingDirectory = Path.GetDirectoryName(installerPath),
                    UseShellExecute = true,
                    Verb = "runas"
                };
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
                    throw new InvalidOperationException("The .NET installer could not be started.");
                }
            }
            catch
            {
                installerLock.Dispose();
                installerLock = null;
                throw;
            }
        }

        internal static bool VerifySha512(string filePath, string expectedSha512)
        {
            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return VerifySha512(stream, expectedSha512);
            }
        }

        private static bool VerifySha512(Stream stream, string expectedSha512)
        {
            if (string.IsNullOrWhiteSpace(expectedSha512) || expectedSha512.Length != 128)
            {
                return false;
            }
            stream.Position = 0;
            byte[] actual;
            using (SHA512 sha512 = SHA512.Create())
            {
                actual = sha512.ComputeHash(stream);
            }
            string actualHex = BitConverter.ToString(actual).Replace("-", string.Empty);
            return string.Equals(actualHex, expectedSha512, StringComparison.OrdinalIgnoreCase);
        }

        private PrerequisiteInstallationResult ValidateInstallation(
            int exitCode,
            string installedVersion,
            IProgress<PrerequisiteProgress> progress)
        {
            bool restartRequired = exitCode == 3010;
            if (exitCode != 0 && !restartRequired)
            {
                throw new InvalidOperationException(
                    "The .NET installer failed with exit code "
                    + exitCode.ToString(CultureInfo.InvariantCulture) + ".");
            }

            Report(progress, "recheck", installedVersion, 0, null);
            SystemRequirementsReport report = requirementsService.Check();
            if (!restartRequired && report.DotNetDesktopRuntime.State != RequirementState.Ready)
            {
                throw new InvalidOperationException(".NET 8 Desktop Runtime was not detected after installation.");
            }

            return new PrerequisiteInstallationResult
            {
                Success = true,
                RestartRequired = restartRequired,
                ExitCode = exitCode,
                InstalledVersion = installedVersion
            };
        }

        private PrerequisiteInstallationResult ValidateFrameworkInstallation(
            int exitCode,
            string installedVersion,
            IProgress<PrerequisiteProgress> progress)
        {
            bool restartRequired = exitCode == 3010;
            if (exitCode != 0 && !restartRequired)
            {
                throw new InvalidOperationException(
                    "The .NET Framework installer failed with exit code "
                    + exitCode.ToString(CultureInfo.InvariantCulture) + ".");
            }

            Report(progress, "framework-recheck", installedVersion, 0, null);
            SystemRequirementsReport report = requirementsService.Check();
            if (!restartRequired && report.DotNetFramework.State != RequirementState.Ready)
            {
                throw new InvalidOperationException(".NET Framework 4.7.2 was not detected after installation.");
            }

            return new PrerequisiteInstallationResult
            {
                Success = true,
                RestartRequired = restartRequired,
                ExitCode = exitCode,
                InstalledVersion = installedVersion
            };
        }

        private static void Report(
            IProgress<PrerequisiteProgress> progress,
            string stage,
            string details,
            long bytesReceived,
            long? totalBytes)
        {
            progress?.Report(new PrerequisiteProgress
            {
                Stage = stage,
                Details = details,
                BytesReceived = bytesReceived,
                TotalBytes = totalBytes
            });
        }

        private static void DeleteStageFiles(string stagePath, params string[] files)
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
            metadataService.Dispose();
        }
    }
}
