using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class DotNetReleaseMetadataService : IDisposable
    {
        private const int MaximumMetadataBytes = 16 * 1024 * 1024;
        private static readonly Uri MetadataUri = new Uri(
            "https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json");
        private readonly HttpClient client;

        public DotNetReleaseMetadataService()
        {
            client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GDPIUI-Updater/1.0");
        }

        public async Task<RuntimeInstallerAsset> GetLatestDesktopRuntimeAsync(
            string runtimeIdentifier,
            CancellationToken cancellationToken)
        {
            string json = await DownloadMetadataAsync(cancellationToken).ConfigureAwait(false);
            return ParseLatestDesktopRuntime(json, runtimeIdentifier);
        }

        private async Task<string> DownloadMetadataAsync(CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                MetadataUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                Uri finalUri = response.RequestMessage.RequestUri;
                if (!IsAllowedMicrosoftDownloadUri(finalUri))
                {
                    throw new InvalidDataException("The .NET metadata request was redirected to an untrusted host.");
                }

                long? length = response.Content.Headers.ContentLength;
                if (length.HasValue && length.Value > MaximumMetadataBytes)
                {
                    throw new InvalidDataException("The .NET release metadata is unexpectedly large.");
                }

                using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (output.Length + read > MaximumMetadataBytes)
                        {
                            throw new InvalidDataException("The .NET release metadata is unexpectedly large.");
                        }
                        output.Write(buffer, 0, read);
                    }
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }

        internal static RuntimeInstallerAsset ParseLatestDesktopRuntime(string json, string runtimeIdentifier)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("The .NET release metadata is empty.");
            }
            if (!IsSupportedRuntimeIdentifier(runtimeIdentifier))
            {
                throw new PlatformNotSupportedException("Unsupported Windows architecture.");
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer
            {
                MaxJsonLength = MaximumMetadataBytes,
                RecursionLimit = 100
            };
            Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            string latestRelease = GetString(root, "latest-release");
            if (!IsValidReleaseVersion(latestRelease))
            {
                throw new InvalidDataException("The latest .NET 8 release version is invalid.");
            }

            object[] releases = GetArray(root, "releases");
            Dictionary<string, object> release = releases
                .OfType<Dictionary<string, object>>()
                .FirstOrDefault(item => string.Equals(
                    GetString(item, "release-version"), latestRelease, StringComparison.Ordinal));
            if (release == null)
            {
                throw new InvalidDataException("The latest .NET 8 release entry is missing.");
            }

            return ParseDesktopRuntimeAsset(release, latestRelease, runtimeIdentifier);
        }

        private static RuntimeInstallerAsset ParseDesktopRuntimeAsset(
            IDictionary<string, object> release,
            string releaseVersion,
            string runtimeIdentifier)
        {
            Dictionary<string, object> desktop = GetObject(release, "windowsdesktop");
            object[] files = GetArray(desktop, "files");
            string architecture = runtimeIdentifier.Substring(4);
            string logicalName = "windowsdesktop-runtime-win-" + architecture + ".exe";
            Dictionary<string, object> file = files
                .OfType<Dictionary<string, object>>()
                .FirstOrDefault(item =>
                    string.Equals(GetString(item, "rid"), runtimeIdentifier, StringComparison.Ordinal)
                    && string.Equals(GetString(item, "name"), logicalName, StringComparison.Ordinal));
            if (file == null)
            {
                throw new InvalidDataException("A matching .NET Desktop Runtime installer is missing.");
            }

            string hash = GetString(file, "hash");
            Uri downloadUri;
            string expectedDownloadName = "windowsdesktop-runtime-" + releaseVersion
                + "-win-" + architecture + ".exe";
            if (!Uri.TryCreate(GetString(file, "url"), UriKind.Absolute, out downloadUri)
                || !IsAllowedMicrosoftDownloadUri(downloadUri)
                || !IsValidSha512(hash)
                || !string.Equals(Path.GetFileName(downloadUri.AbsolutePath), expectedDownloadName, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The .NET Desktop Runtime asset metadata is invalid.");
            }

            return new RuntimeInstallerAsset
            {
                ReleaseVersion = releaseVersion,
                RuntimeIdentifier = runtimeIdentifier,
                FileName = expectedDownloadName,
                DownloadUri = downloadUri,
                Sha512 = hash.ToUpperInvariant()
            };
        }

        internal static bool IsAllowedMicrosoftDownloadUri(Uri uri)
        {
            if (uri == null || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string host = uri.IdnHost;
            return string.Equals(host, "builds.dotnet.microsoft.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "download.visualstudio.microsoft.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "download.microsoft.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "dotnetcli.azureedge.net", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "dotnetcli.blob.core.windows.net", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSupportedRuntimeIdentifier(string runtimeIdentifier)
        {
            return runtimeIdentifier == "win-x64"
                || runtimeIdentifier == "win-x86"
                || runtimeIdentifier == "win-arm64";
        }

        private static bool IsValidReleaseVersion(string value)
        {
            Version version;
            return !string.IsNullOrWhiteSpace(value)
                && value.IndexOf("-", StringComparison.Ordinal) < 0
                && Version.TryParse(value, out version)
                && version.Major == 8;
        }

        private static bool IsValidSha512(string value)
        {
            return !string.IsNullOrWhiteSpace(value)
                && value.Length == 128
                && value.All(character => Uri.IsHexDigit(character));
        }

        private static string GetString(IDictionary<string, object> source, string key)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value) || !(value is string))
            {
                throw new InvalidDataException("The .NET release metadata field is missing: " + key);
            }
            return (string)value;
        }

        private static object[] GetArray(IDictionary<string, object> source, string key)
        {
            object value;
            object[] array;
            if (source == null || !source.TryGetValue(key, out value) || (array = value as object[]) == null)
            {
                throw new InvalidDataException("The .NET release metadata array is missing: " + key);
            }
            return array;
        }

        private static Dictionary<string, object> GetObject(IDictionary<string, object> source, string key)
        {
            object value;
            Dictionary<string, object> result;
            if (source == null
                || !source.TryGetValue(key, out value)
                || (result = value as Dictionary<string, object>) == null)
            {
                throw new InvalidDataException("The .NET release metadata object is missing: " + key);
            }
            return result;
        }

        public void Dispose()
        {
            client.Dispose();
        }
    }
}
