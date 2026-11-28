using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using RollbackHelperFromCDPIUI.Models;

namespace RollbackHelperFromCDPIUI.Services
{
    internal sealed class GitHubReleaseService : IDisposable
    {
        private const int MaximumMetadataBytes = 4 * 1024 * 1024;
        private const long MinimumInstallerBytes = 1024 * 1024;
        private const long MaximumInstallerBytes = 256L * 1024L * 1024L;
        private const string RepositoryPath = "/Storik4pro/goodbyeDPI-UI";
        private static readonly Uri LatestReleaseUri = new Uri(
            "https://api.github.com/repos/Storik4pro/goodbyeDPI-UI/releases/latest");
        private readonly HttpClient client;

        public GitHubReleaseService()
        {
            client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 8
            }) { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GDPIUI-Rollback/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }

        public async Task<LegacyReleaseAsset> GetLatestInstallerAsync(
            CancellationToken cancellationToken)
        {
            string json = await DownloadMetadataAsync(cancellationToken).ConfigureAwait(false);
            JavaScriptSerializer serializer = new JavaScriptSerializer
            {
                MaxJsonLength = MaximumMetadataBytes,
                RecursionLimit = 100
            };
            IDictionary<string, object> root = serializer.DeserializeObject(json)
                as IDictionary<string, object>;
            if (root == null || GetBoolean(root, "draft") || GetBoolean(root, "prerelease"))
            {
                throw new InvalidDataException("GitHub returned an unsupported release.");
            }

            string version = GetString(root, "tag_name");
            ValidateVersion(version);
            object[] assets = GetArray(root, "assets");
            IDictionary<string, object>[] installers = assets
                .OfType<IDictionary<string, object>>()
                .Where(asset => string.Equals(
                    TryGetString(asset, "name"), "installer.exe", StringComparison.Ordinal))
                .ToArray();
            if (installers.Length != 1)
            {
                throw new InvalidDataException("The latest release must contain exactly one installer.exe asset.");
            }

            IDictionary<string, object> installer = installers[0];
            long size = Convert.ToInt64(installer["size"]);
            if (size < MinimumInstallerBytes || size > MaximumInstallerBytes)
            {
                throw new InvalidDataException("The GoodbyeDPI-UI installer size is outside the safety limit.");
            }
            string digest = GetString(installer, "digest");
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                || !IsSha256(digest.Substring(7)))
            {
                throw new InvalidDataException("GitHub did not publish a valid SHA-256 digest for installer.exe.");
            }

            Uri downloadUri;
            if (!Uri.TryCreate(
                    GetString(installer, "browser_download_url"),
                    UriKind.Absolute,
                    out downloadUri)
                || !IsExpectedInstallerUri(downloadUri, version))
            {
                throw new InvalidDataException("The GoodbyeDPI-UI installer URL is not trusted.");
            }
            return new LegacyReleaseAsset
            {
                Version = version,
                DownloadUri = downloadUri,
                Sha256 = digest.Substring(7).ToLowerInvariant(),
                Size = size
            };
        }

        public async Task DownloadInstallerAsync(
            LegacyReleaseAsset asset,
            string destinationPath,
            IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (asset == null)
            {
                throw new ArgumentNullException("asset");
            }
            string partPath = destinationPath + ".part";
            if (File.Exists(partPath))
            {
                File.Delete(partPath);
            }
            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }

            try
            {
                using (HttpResponseMessage response = await client.GetAsync(
                    asset.DownloadUri,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    if (!IsAllowedAssetResponseUri(response.RequestMessage.RequestUri))
                    {
                        throw new InvalidDataException("The installer download was redirected to an untrusted host.");
                    }
                    long? contentLength = response.Content.Headers.ContentLength;
                    if (contentLength.HasValue && contentLength.Value != asset.Size)
                    {
                        throw new InvalidDataException("The installer size does not match the GitHub release metadata.");
                    }

                    using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (FileStream output = new FileStream(
                        partPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        81920,
                        FileOptions.WriteThrough))
                    {
                        byte[] buffer = new byte[81920];
                        long received = 0;
                        int read;
                        while ((read = await input.ReadAsync(
                            buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            received += read;
                            if (received > asset.Size || received > MaximumInstallerBytes)
                            {
                                throw new InvalidDataException("The installer exceeded its published size.");
                            }
                            await output.WriteAsync(
                                buffer, 0, read, cancellationToken).ConfigureAwait(false);
                            progress?.Report(new DownloadProgress
                            {
                                BytesReceived = received,
                                TotalBytes = asset.Size
                            });
                        }
                        output.Flush(true);
                        if (received != asset.Size)
                        {
                            throw new InvalidDataException("The installer download is incomplete.");
                        }
                    }
                }

                string actualHash = ComputeSha256(partPath);
                if (!string.Equals(actualHash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The installer SHA-256 does not match the GitHub digest.");
                }
                ValidateInstallerIdentity(partPath);
                File.Move(partPath, destinationPath);
                FileLogService.Info(
                    "Release",
                    "Verified installer.exe. Version=" + asset.Version
                    + "; Size=" + asset.Size
                    + "; SHA256=" + asset.Sha256);
            }
            finally
            {
                if (File.Exists(partPath))
                {
                    File.Delete(partPath);
                }
            }
        }

        internal static void ValidateInstallerIdentity(string installerPath)
        {
            // The official 1.2.14 installer is not Authenticode-signed. Its trust
            // boundary is the digest published by the GitHub release API; the PE
            // product metadata below additionally rejects an unrelated executable.
            FileVersionInfo version = FileVersionInfo.GetVersionInfo(installerPath);
            if (!string.Equals(
                    (version.ProductName ?? string.Empty).Trim(),
                    "GoodbyeDPI UI",
                    StringComparison.Ordinal)
                || !string.Equals(
                    (version.FileDescription ?? string.Empty).Trim(),
                    "GoodbyeDPI UI Setup",
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException("The downloaded executable is not the GoodbyeDPI-UI installer.");
            }
        }

        internal static bool IsAllowedAssetResponseUri(Uri uri)
        {
            return IsHttpsHost(uri, "github.com")
                || IsHttpsHost(uri, "release-assets.githubusercontent.com")
                || IsHttpsHost(uri, "objects.githubusercontent.com");
        }

        private async Task<string> DownloadMetadataAsync(CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                LatestReleaseUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if (!IsHttpsHost(response.RequestMessage.RequestUri, "api.github.com")
                    || !string.Equals(
                        response.RequestMessage.RequestUri.AbsolutePath,
                        LatestReleaseUri.AbsolutePath,
                        StringComparison.Ordinal))
                {
                    throw new InvalidDataException("GitHub release metadata was redirected unexpectedly.");
                }
                long? length = response.Content.Headers.ContentLength;
                if (length.HasValue && length.Value > MaximumMetadataBytes)
                {
                    throw new InvalidDataException("GitHub release metadata is unexpectedly large.");
                }
                using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = await input.ReadAsync(
                        buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (output.Length + read > MaximumMetadataBytes)
                        {
                            throw new InvalidDataException("GitHub release metadata is unexpectedly large.");
                        }
                        output.Write(buffer, 0, read);
                    }
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }

        private static string ComputeSha256(string filePath)
        {
            using (FileStream stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan))
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty)
                    .ToLowerInvariant();
            }
        }

        private static bool IsExpectedInstallerUri(Uri uri, string version)
        {
            return IsHttpsHost(uri, "github.com")
                && string.Equals(
                    Uri.UnescapeDataString(uri.AbsolutePath),
                    RepositoryPath + "/releases/download/" + version + "/installer.exe",
                    StringComparison.Ordinal);
        }

        private static bool IsHttpsHost(Uri uri, string host)
        {
            return uri != null
                && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase);
        }

        private static void ValidateVersion(string value)
        {
            Version parsed;
            if (string.IsNullOrWhiteSpace(value)
                || value.IndexOf("-", StringComparison.Ordinal) >= 0
                || !Version.TryParse(value, out parsed)
                || parsed.Build < 0)
            {
                throw new InvalidDataException("The GoodbyeDPI-UI release version is invalid.");
            }
        }

        private static bool IsSha256(string value)
        {
            return value != null && value.Length == 64 && value.All(character =>
                character >= '0' && character <= '9'
                || character >= 'a' && character <= 'f'
                || character >= 'A' && character <= 'F');
        }

        private static bool GetBoolean(IDictionary<string, object> source, string key)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value))
            {
                throw new InvalidDataException("GitHub release field is missing: " + key);
            }
            return Convert.ToBoolean(value);
        }

        private static string GetString(IDictionary<string, object> source, string key)
        {
            string value = TryGetString(source, key);
            if (value == null)
            {
                throw new InvalidDataException("GitHub release field is missing: " + key);
            }
            return value;
        }

        private static string TryGetString(IDictionary<string, object> source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value) ? value as string : null;
        }

        private static object[] GetArray(IDictionary<string, object> source, string key)
        {
            object value;
            object[] result;
            if (source == null
                || !source.TryGetValue(key, out value)
                || (result = value as object[]) == null)
            {
                throw new InvalidDataException("GitHub release array is missing: " + key);
            }
            return result;
        }

        public void Dispose()
        {
            client.Dispose();
        }
    }
}
