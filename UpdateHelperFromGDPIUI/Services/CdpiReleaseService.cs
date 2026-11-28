using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class CdpiReleaseService : IDisposable
    {
        private const int MaximumMetadataBytes = 4 * 1024 * 1024;
        private const string GitHubRepositoryPath = "/Storik4pro/cdpiui";
        private static readonly Uri GitHubLatestUri = new Uri(
            "https://github.com/Storik4pro/cdpiui/releases/latest");
        private static readonly Uri GitLabLatestUri = new Uri(
            "https://gitlab.com/api/v4/projects/74547473/releases/permalink/latest");
        private readonly HttpClient client;

        public CdpiReleaseService()
        {
            client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 8
            }) { Timeout = TimeSpan.FromSeconds(45) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GDPIUI-Updater/1.0");
        }

        public async Task<CdpiReleaseAsset> GetLatestReleaseAsync(
            CdpiReleaseSource source,
            CdpiInstallationMode mode,
            CancellationToken cancellationToken)
        {
            string assetName = mode == CdpiInstallationMode.Msi ? "Setup.msi" : "_portable.zip";
            string version;
            Uri downloadUri;
            if (source == CdpiReleaseSource.GitHub)
            {
                version = await ResolveGitHubLatestVersionAsync(cancellationToken).ConfigureAwait(false);
                downloadUri = BuildGitHubAssetUri(version, assetName);
            }
            else
            {
                KeyValuePair<string, Uri> gitLabRelease = await GetGitLabLatestAssetAsync(
                    assetName, cancellationToken).ConfigureAwait(false);
                version = gitLabRelease.Key;
                downloadUri = gitLabRelease.Value;
            }

            string sha256 = await GetGitHubAssetDigestAsync(
                version, assetName, cancellationToken).ConfigureAwait(false);
            return new CdpiReleaseAsset
            {
                Source = source,
                Mode = mode,
                Version = version,
                FileName = assetName,
                DownloadUri = downloadUri,
                Sha256 = sha256
            };
        }

        private async Task<string> ResolveGitHubLatestVersionAsync(CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                GitHubLatestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                Uri finalUri = response.RequestMessage.RequestUri;
                string prefix = GitHubRepositoryPath + "/releases/tag/";
                if (!IsGitHubUri(finalUri) || !finalUri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("GitHub did not resolve the latest CDPIUI release to a trusted tag.");
                }
                string version = Uri.UnescapeDataString(finalUri.AbsolutePath.Substring(prefix.Length));
                ValidateVersion(version);
                return version;
            }
        }

        private async Task<KeyValuePair<string, Uri>> GetGitLabLatestAssetAsync(
            string assetName,
            CancellationToken cancellationToken)
        {
            string json = await DownloadTextAsync(
                GitLabLatestUri, IsGitLabMetadataUri, cancellationToken).ConfigureAwait(false);
            JavaScriptSerializer serializer = new JavaScriptSerializer
            {
                MaxJsonLength = MaximumMetadataBytes,
                RecursionLimit = 100
            };
            Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            string version = GetString(root, "tag_name");
            ValidateVersion(version);
            Dictionary<string, object> assets = GetObject(root, "assets");
            object[] links = GetArray(assets, "links");
            Dictionary<string, object> link = links.OfType<Dictionary<string, object>>()
                .FirstOrDefault(item => string.Equals(
                    GetString(item, "name"), assetName, StringComparison.Ordinal));
            if (link == null)
            {
                throw new InvalidDataException("The required CDPIUI GitLab release asset is missing.");
            }

            string rawUrl = TryGetString(link, "direct_asset_url") ?? GetString(link, "url");
            Uri assetUri;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out assetUri))
            {
                throw new InvalidDataException("The CDPIUI GitLab asset URL is not trusted.");
            }
            assetUri = NormalizeGitLabAssetUri(assetUri);
            if (!IsGitLabAssetUri(assetUri, assetName))
            {
                throw new InvalidDataException("The CDPIUI GitLab asset URL is not trusted.");
            }
            return new KeyValuePair<string, Uri>(version, assetUri);
        }

        private async Task<string> GetGitHubAssetDigestAsync(
            string version,
            string assetName,
            CancellationToken cancellationToken)
        {
            Uri expandedAssetsUri = new Uri(
                "https://github.com/Storik4pro/cdpiui/releases/expanded_assets/"
                + Uri.EscapeDataString(version));
            string html = await DownloadTextAsync(
                expandedAssetsUri, IsGitHubUri, cancellationToken).ConfigureAwait(false);
            return ParseGitHubAssetDigest(html, version, assetName);
        }

        private static Uri BuildGitHubAssetUri(string version, string assetName)
        {
            return new Uri("https://github.com" + GitHubRepositoryPath + "/releases/download/"
                + Uri.EscapeDataString(version) + "/" + assetName);
        }

        internal static string ParseGitHubAssetDigest(string html, string version, string assetName)
        {
            ValidateVersion(version);
            if (assetName != "Setup.msi" && assetName != "_portable.zip")
            {
                throw new InvalidDataException("Unexpected CDPIUI release asset name.");
            }
            string href = GitHubRepositoryPath + "/releases/download/"
                + Uri.EscapeDataString(version) + "/" + assetName;
            string quote = ((char)34).ToString();
            string pattern = "href=" + quote + Regex.Escape(href) + quote
                + "[\\s\\S]{0,3000}?value=" + quote
                + "sha256:(?<hash>[0-9a-fA-F]{64})" + quote;
            Match match = Regex.Match(html ?? string.Empty, pattern, RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                throw new InvalidDataException("GitHub did not publish a SHA-256 digest for the CDPIUI asset.");
            }
            return match.Groups["hash"].Value.ToUpperInvariant();
        }

        private static void ValidateVersion(string value)
        {
            Version parsed;
            if (string.IsNullOrWhiteSpace(value)
                || value.IndexOf("-", StringComparison.Ordinal) >= 0
                || !Version.TryParse(value, out parsed)
                || parsed.Build < 0)
            {
                throw new InvalidDataException("The CDPIUI release version is invalid.");
            }
        }

        private async Task<string> DownloadTextAsync(
            Uri uri,
            Func<Uri, bool> finalUriValidator,
            CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if (!finalUriValidator(response.RequestMessage.RequestUri))
                {
                    throw new InvalidDataException("Release metadata was redirected to an untrusted host.");
                }
                long? length = response.Content.Headers.ContentLength;
                if (length.HasValue && length.Value > MaximumMetadataBytes)
                {
                    throw new InvalidDataException("CDPIUI release metadata is unexpectedly large.");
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
                            throw new InvalidDataException("CDPIUI release metadata is unexpectedly large.");
                        }
                        output.Write(buffer, 0, read);
                    }
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }

        private static bool IsGitHubUri(Uri uri)
        {
            return IsHttpsHost(uri, "github.com")
                && uri.AbsolutePath.StartsWith(GitHubRepositoryPath + "/releases/", StringComparison.Ordinal);
        }

        private static bool IsGitLabMetadataUri(Uri uri)
        {
            return IsHttpsHost(uri, "gitlab.com")
                && uri.AbsolutePath.StartsWith("/api/v4/projects/74547473/releases/", StringComparison.Ordinal);
        }

        private static bool IsGitLabAssetUri(Uri uri, string assetName)
        {
            if (!IsHttpsHost(uri, "gitlab.com")
                || !string.Equals(Path.GetFileName(uri.AbsolutePath), assetName, StringComparison.Ordinal))
            {
                return false;
            }
            string path = Uri.UnescapeDataString(uri.AbsolutePath);
            while (path.Contains("//"))
            {
                path = path.Replace("//", "/");
            }
            return path.StartsWith("/api/v4/projects/Storik4/CDPI-UI/uploads/", StringComparison.Ordinal)
                || path.StartsWith("/api/v4/projects/74547473/uploads/", StringComparison.Ordinal);
        }

        internal static Uri NormalizeGitLabAssetUri(Uri uri)
        {
            if (!IsHttpsHost(uri, "gitlab.com"))
            {
                return uri;
            }

            string path = uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
            while (path.Contains("//"))
            {
                path = path.Replace("//", "/");
            }
            UriBuilder builder = new UriBuilder(uri)
            {
                Path = "/" + path.TrimStart('/')
            };
            return builder.Uri;
        }

        internal static bool IsAllowedAssetResponseUri(CdpiReleaseSource source, Uri uri)
        {
            if (source == CdpiReleaseSource.GitHub)
            {
                return IsHttpsHost(uri, "github.com")
                    || IsHttpsHost(uri, "release-assets.githubusercontent.com")
                    || IsHttpsHost(uri, "objects.githubusercontent.com");
            }
            return IsHttpsHost(uri, "gitlab.com");
        }

        private static bool IsHttpsHost(Uri uri, string host)
        {
            return uri != null
                && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetString(IDictionary<string, object> source, string key)
        {
            string value = TryGetString(source, key);
            if (value == null)
            {
                throw new InvalidDataException("The CDPIUI release field is missing: " + key);
            }
            return value;
        }

        private static string TryGetString(IDictionary<string, object> source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value) ? value as string : null;
        }

        private static Dictionary<string, object> GetObject(IDictionary<string, object> source, string key)
        {
            object value;
            Dictionary<string, object> result;
            if (source == null
                || !source.TryGetValue(key, out value)
                || (result = value as Dictionary<string, object>) == null)
            {
                throw new InvalidDataException("The CDPIUI release object is missing: " + key);
            }
            return result;
        }

        private static object[] GetArray(IDictionary<string, object> source, string key)
        {
            object value;
            object[] result;
            if (source == null
                || !source.TryGetValue(key, out value)
                || (result = value as object[]) == null)
            {
                throw new InvalidDataException("The CDPIUI release array is missing: " + key);
            }
            return result;
        }

        public void Dispose()
        {
            client.Dispose();
        }
    }
}
