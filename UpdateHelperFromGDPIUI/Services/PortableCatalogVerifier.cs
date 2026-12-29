using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class PortableCatalogVerifier
    {
        private const string CatalogFileName = "catalog.cat";
        private const string CatalogContentType = "1.3.6.1.4.1.311.10.1";
        private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

        private const string TrustedCertificateSha256 =
            "F31C6790749D50CCD05031A0CCFAF89BF50706ACF704034BE34161A27B669358";

        public static async Task VerifyAsync(
            string directory,
            CancellationToken cancellationToken)
        {
            directory = Path.GetFullPath(directory);
            string catalogPath = Path.Combine(directory, CatalogFileName);
            if (!File.Exists(catalogPath)
                || !File.Exists(Path.Combine(directory, "CDPIUI.exe"))
                || !File.Exists(Path.Combine(directory, "CDPIUI_TrayIcon.exe")))
            {
                throw new InvalidDataException(
                    "The portable CDPIUI package is incomplete.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(
                () => VerifyCatalogContents(catalogPath, directory, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        private static void VerifyCatalogContents(
            string catalogPath,
            string directory,
            CancellationToken cancellationToken)
        {
            int memberCount = CountPackageMembers(directory, catalogPath, cancellationToken);

            // Keep the verified catalog open for reading until the file-hash
            // verification finishes so it cannot be replaced in between.
            using (FileStream catalog = new FileStream(
                catalogPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                VerifyCatalogSignature(catalog);
                cancellationToken.ThrowIfCancellationRequested();
                VerifyFileHashes(directory, memberCount, cancellationToken);
            }
        }

        private static int CountPackageMembers(
            string directory,
            string catalogPath,
            CancellationToken cancellationToken)
        {
            int count = 0;
            Stack<string> directories = new Stack<string>();
            directories.Push(directory);
            while (directories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string current = directories.Pop();
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException(
                        "A reparse point cannot be verified as a catalog member: " + current);
                }

                foreach (string path in Directory.EnumerateFileSystemEntries(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException(
                            "A reparse point cannot be verified as a catalog member: " + path);
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        directories.Push(path);
                    }
                    else if (!string.Equals(path, catalogPath, StringComparison.OrdinalIgnoreCase))
                    {
                        // Test-FileCatalog skips catalog.cat by name. Do not
                        // let a second catalog with that name evade the check.
                        if (string.Equals(Path.GetFileName(path), CatalogFileName,
                            StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException(
                                "Unexpected nested portable catalog: " + path);
                        }

                        count++;
                    }
                }
            }

            if (count == 0)
            {
                throw new InvalidDataException(
                    "The portable CDPIUI package contains no catalog members.");
            }

            return count;
        }

        private static void VerifyCatalogSignature(FileStream catalog)
        {
            if (catalog.Length <= 0 || catalog.Length > 64L * 1024L * 1024L)
            {
                throw new InvalidDataException("The portable catalog size is invalid.");
            }

            using (BinaryReader reader = new BinaryReader(catalog, Encoding.UTF8, true))
            {
                SignedCms cms = new SignedCms();
                cms.Decode(reader.ReadBytes((int)catalog.Length));
                if (cms.ContentInfo.ContentType.Value != CatalogContentType
                    || cms.SignerInfos.Count != 1)
                {
                    throw new InvalidDataException(
                        "The portable catalog signature format is invalid.");
                }

                SignerInfo signer = cms.SignerInfos[0];
                using (X509Certificate2 certificate = signer.Certificate)
                using (SHA256 sha256 = SHA256.Create())
                {
                    if (certificate == null || signer.DigestAlgorithm.Value != Sha256Oid
                        || !string.Equals(
                            BitConverter.ToString(sha256.ComputeHash(certificate.RawData)).Replace("-", ""),
                            TrustedCertificateSha256,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            "The portable catalog certificate is not trusted by GDPIUI-Updater.");
                    }

                    DateTime now = DateTime.UtcNow;
                    if (now < certificate.NotBefore.ToUniversalTime()
                        || now > certificate.NotAfter.ToUniversalTime())
                    {
                        throw new InvalidDataException(
                            "The portable catalog certificate is outside its validity period.");
                    }

                    // Verify the actual CMS signature with the pinned certificate.
                    // A certificate extracted from a catalog is not proof of signing.
                    cms.CheckSignature(true);
                }
            }
        }

        private static void VerifyFileHashes(
            string directory,
            int memberCount,
            CancellationToken cancellationToken)
        {
            // New-FileCatalog v2 stores full-file SHA-256 hashes with relative
            // paths. Test-FileCatalog validates both complete sets, rather than
            // Authenticode SIP hashes and the machine's certificate-chain trust.
            const string script = @"$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try {
    Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1') -ErrorAction Stop
    Set-Location -LiteralPath $env:CDPIUI_PACK
    $result = Microsoft.PowerShell.Security\Test-FileCatalog -CatalogFilePath 'catalog.cat' -Path '.' -FilesToSkip 'catalog.cat' -Detailed
    $expected = [int]$env:CDPIUI_EXPECTED_COUNT
    if ($result.Status.ToString() -ne 'Valid' -or
        $result.HashAlgorithm -ne 'SHA256' -or
        $result.CatalogItems.Count -ne $expected -or
        $result.PathItems.Count -ne $expected) {
        throw ('Catalog validation failed. Status=' + $result.Status + '; catalog files=' + $result.CatalogItems.Count + '; package files=' + $result.PathItems.Count + '; expected=' + $expected)
    }
    [Console]::WriteLine('Valid')
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}";

            string powershell = Path.Combine(
                Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = powershell,
                Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand "
                    + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.EnvironmentVariables["CDPIUI_PACK"] = directory;
            startInfo.EnvironmentVariables["CDPIUI_EXPECTED_COUNT"] =
                memberCount.ToString(CultureInfo.InvariantCulture);
            startInfo.EnvironmentVariables["PSModulePath"] = Path.Combine(
                Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");

            using (Process process = new Process { StartInfo = startInfo })
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!process.Start())
                {
                    throw new InvalidOperationException("The catalog verifier could not be started.");
                }

                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                Stopwatch elapsed = Stopwatch.StartNew();
                try
                {
                    while (!process.WaitForExit(200))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (elapsed.Elapsed > TimeSpan.FromMinutes(5))
                        {
                            throw new TimeoutException("The portable catalog verification timed out.");
                        }
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    string stdout = output.GetAwaiter().GetResult().Trim();
                    string stderr = error.GetAwaiter().GetResult().Trim();
                    if (process.ExitCode != 0 || stdout != "Valid" || stderr.Length != 0)
                    {
                        throw new InvalidDataException(
                            "The portable catalog file verification failed. Exit code: "
                            + process.ExitCode + ". " + stderr);
                    }
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        process.WaitForExit();
                    }
                }
            }
        }
    }
}
