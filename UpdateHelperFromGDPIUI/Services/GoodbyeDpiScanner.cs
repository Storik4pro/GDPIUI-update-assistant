using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class GoodbyeDpiScanner
    {
        private const long MaximumPresetSize = 8L * 1024L * 1024L;

        private static readonly HashSet<string> IgnoredPresetFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "_supported_params.json",
            "goodcheck.json"
        };

        private static readonly Regex QuotedResourcePattern = new Regex(
            "['\\x22](?<path>[^'\\x22]+\\.(?:txt|bin))['\\x22]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex TokenResourcePattern = new Regex(
            "(?<path>(?:[A-Za-z]:[\\\\/])?[^\\s'\\x22|;,]+\\.(?:txt|bin))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer
        {
            MaxJsonLength = 8 * 1024 * 1024,
            RecursionLimit = 128
        };

        public static bool LooksLikeSource(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return false;
            }

            try
            {
                string root = Path.GetFullPath(path);
                return Directory.Exists(Path.Combine(root, "data"))
                    || Directory.Exists(Path.Combine(root, "chkpreset"));
            }
            catch
            {
                return false;
            }
        }

        public ScanResult Scan(string sourceRoot, CancellationToken cancellationToken)
        {
            ScanResult result = new ScanResult();
            Dictionary<string, MigrationItem> itemsByPath = new Dictionary<string, MigrationItem>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
            {
                AddDiagnostic(result, DiagnosticSeverity.Error, "SOURCE_NOT_FOUND", "The selected source folder does not exist.", sourceRoot);
                return result;
            }

            string normalizedRoot;
            try
            {
                normalizedRoot = Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception exception)
            {
                AddDiagnostic(result, DiagnosticSeverity.Error, "SOURCE_PATH_INVALID", exception.Message, sourceRoot);
                return result;
            }

            result.SourceRoot = normalizedRoot;
            if (!LooksLikeSource(normalizedRoot))
            {
                AddDiagnostic(result, DiagnosticSeverity.Error, "SOURCE_NOT_RECOGNIZED", "The folder does not contain a GoodbyeDPI-UI data directory.", normalizedRoot);
                return result;
            }

            ScanPresetDirectory(Path.Combine(normalizedRoot, "data", "settings", "presets"), normalizedRoot, result, itemsByPath, cancellationToken, false);
            ScanPresetDirectory(Path.Combine(normalizedRoot, "chkpreset"), normalizedRoot, result, itemsByPath, cancellationToken, true);
            ScanApplicationSettings(normalizedRoot, result, itemsByPath, cancellationToken);
            ScanSiteLists(normalizedRoot, result, itemsByPath, cancellationToken);

            foreach (MigrationItem preset in result.OfKind(MigrationItemKind.Preset).ToList())
            {
                cancellationToken.ThrowIfCancellationRequested();
                DiscoverPresetResources(normalizedRoot, preset, result, itemsByPath);
            }

            if (result.Items.Count == 0)
            {
                AddDiagnostic(result, DiagnosticSeverity.Error, "NO_USER_DATA", "No migratable GoodbyeDPI-UI data was found.", normalizedRoot);
            }

            result.Items.Sort((left, right) => string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static void ScanPresetDirectory(
            string presetsRoot,
            string sourceRoot,
            ScanResult result,
            IDictionary<string, MigrationItem> itemsByPath,
            CancellationToken cancellationToken,
            bool unclassified)
        {
            foreach (string file in EnumerateFilesSafely(presetsRoot, ".json", result, cancellationToken))
            {
                if (IgnoredPresetFiles.Contains(Path.GetFileName(file)))
                {
                    continue;
                }

                AddItem(
                    result,
                    itemsByPath,
                    sourceRoot,
                    file,
                    MigrationItemKind.Preset,
                    unclassified ? "unclassified" : GetPresetComponent(sourceRoot, file));
            }
        }

        private static void ScanApplicationSettings(
            string sourceRoot,
            ScanResult result,
            IDictionary<string, MigrationItem> itemsByPath,
            CancellationToken cancellationToken)
        {
            string settingsRoot = Path.Combine(sourceRoot, "data", "settings");
            if (!Directory.Exists(settingsRoot))
            {
                return;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(settingsRoot, "*", SearchOption.TopDirectoryOnly).ToArray();
            }
            catch (Exception exception)
            {
                AddDiagnostic(result, DiagnosticSeverity.Warning, "SETTINGS_ENUMERATION_FAILED", exception.Message, settingsRoot);
                return;
            }

            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fileName = Path.GetFileName(file);
                string extension = Path.GetExtension(file);
                if (string.Equals(fileName, "FluentUI-Gallery.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(extension, ".ini", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
                {
                    AddItem(result, itemsByPath, sourceRoot, file, MigrationItemKind.ApplicationSetting, "application");
                }
            }
        }

        private static void ScanSiteLists(
            string sourceRoot,
            ScanResult result,
            IDictionary<string, MigrationItem> itemsByPath,
            CancellationToken cancellationToken)
        {
            foreach (string file in EnumerateFilesSafely(Path.Combine(sourceRoot, "data"), ".txt", result, cancellationToken))
            {
                AddItem(result, itemsByPath, sourceRoot, file, MigrationItemKind.SiteList, GetDataComponent(sourceRoot, file));
            }
        }

        private void DiscoverPresetResources(
            string sourceRoot,
            MigrationItem preset,
            ScanResult result,
            IDictionary<string, MigrationItem> itemsByPath)
        {
            string json;
            try
            {
                FileInfo fileInfo = new FileInfo(preset.SourcePath);
                if (fileInfo.Length > MaximumPresetSize)
                {
                    AddDiagnostic(result, DiagnosticSeverity.Warning, "PRESET_TOO_LARGE", "The preset is too large to parse safely. It will still be included.", preset.RelativePath);
                    return;
                }

                json = File.ReadAllText(preset.SourcePath);
            }
            catch (Exception exception)
            {
                AddDiagnostic(result, DiagnosticSeverity.Warning, "PRESET_READ_FAILED", exception.Message, preset.RelativePath);
                return;
            }

            object root;
            try
            {
                root = _serializer.DeserializeObject(json);
            }
            catch (Exception exception)
            {
                AddDiagnostic(result, DiagnosticSeverity.Warning, "PRESET_JSON_INVALID", exception.Message, preset.RelativePath);
                return;
            }

            HashSet<string> candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectResourceCandidates(root, candidates);
            foreach (string candidate in candidates)
            {
                string resourceKind = string.Equals(Path.GetExtension(candidate), ".bin", StringComparison.OrdinalIgnoreCase)
                    ? "binary"
                    : "site-list";
                string resolvedPath;
                bool pointsOutsideSource;
                if (!TryResolveResource(sourceRoot, preset, candidate, out resolvedPath, out pointsOutsideSource))
                {
                    string diagnosticCode = pointsOutsideSource ? "EXTERNAL_RESOURCE_SKIPPED" : "PRESET_RESOURCE_MISSING";
                    result.ResourceReferences.Add(new PresetResourceReference
                    {
                        PresetRelativePath = preset.RelativePath,
                        OriginalReference = candidate,
                        ResourceKind = resourceKind,
                        IsResolved = false,
                        DiagnosticCode = diagnosticCode
                    });
                    AddDiagnostic(
                        result,
                        DiagnosticSeverity.Warning,
                        diagnosticCode,
                        pointsOutsideSource
                            ? "The preset references a file outside the GoodbyeDPI-UI folder. It was not collected automatically."
                            : "A TXT or BIN file referenced by the preset was not found.",
                        preset.RelativePath + " -> " + candidate);
                    continue;
                }

                MigrationItemKind kind = string.Equals(Path.GetExtension(resolvedPath), ".bin", StringComparison.OrdinalIgnoreCase)
                    ? MigrationItemKind.BinaryResource
                    : MigrationItemKind.SiteList;
                MigrationItem resource = AddItem(result, itemsByPath, sourceRoot, resolvedPath, kind, GetDataComponent(sourceRoot, resolvedPath));
                if (resource == null)
                {
                    continue;
                }

                resource.IsPresetDependency = true;
                if (!resource.ReferencedBy.Contains(preset.RelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    resource.ReferencedBy.Add(preset.RelativePath);
                }
                result.ResourceReferences.Add(new PresetResourceReference
                {
                    PresetRelativePath = preset.RelativePath,
                    OriginalReference = candidate,
                    ResourceKind = resourceKind,
                    IsResolved = true,
                    ResolvedRelativePath = resource.RelativePath
                });
            }
        }

        private static void CollectResourceCandidates(object value, ISet<string> candidates)
        {
            if (value == null)
            {
                return;
            }

            string text = value as string;
            if (text != null)
            {
                ExtractResourceCandidates(text, candidates);
                return;
            }

            IDictionary<string, object> dictionary = value as IDictionary<string, object>;
            if (dictionary != null)
            {
                foreach (object child in dictionary.Values)
                {
                    CollectResourceCandidates(child, candidates);
                }
                return;
            }

            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                foreach (object child in enumerable)
                {
                    CollectResourceCandidates(child, candidates);
                }
            }
        }

        private static void ExtractResourceCandidates(string text, ISet<string> candidates)
        {
            foreach (Match match in QuotedResourcePattern.Matches(text))
            {
                AddCleanCandidate(match.Groups["path"].Value, candidates);
            }

            foreach (Match match in TokenResourcePattern.Matches(text))
            {
                AddCleanCandidate(match.Groups["path"].Value, candidates);
            }
        }

        private static void AddCleanCandidate(string rawCandidate, ISet<string> candidates)
        {
            if (string.IsNullOrWhiteSpace(rawCandidate))
            {
                return;
            }

            string candidate = rawCandidate.Trim().Trim((char)34, (char)39, ',', ';');
            int equalsIndex = candidate.LastIndexOf('=');
            if (equalsIndex >= 0 && equalsIndex + 1 < candidate.Length)
            {
                candidate = candidate.Substring(equalsIndex + 1);
            }

            candidate = candidate.TrimStart('@').Trim((char)34, (char)39, ',', ';');
            if (string.Equals(Path.GetExtension(candidate), ".txt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetExtension(candidate), ".bin", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(candidate);
            }
        }

        private static bool TryResolveResource(
            string sourceRoot,
            MigrationItem preset,
            string candidate,
            out string resolvedPath,
            out bool pointsOutsideSource)
        {
            resolvedPath = null;
            pointsOutsideSource = false;
            string normalizedCandidate = candidate.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

            if (Path.IsPathRooted(normalizedCandidate))
            {
                string absoluteCandidate;
                try
                {
                    absoluteCandidate = Path.GetFullPath(normalizedCandidate);
                }
                catch
                {
                    return false;
                }

                if (!IsWithinRoot(sourceRoot, absoluteCandidate))
                {
                    pointsOutsideSource = true;
                    return false;
                }

                if (File.Exists(absoluteCandidate))
                {
                    resolvedPath = absoluteCandidate;
                    return true;
                }

                return false;
            }

            return TryResolveRelativeResource(sourceRoot, preset, normalizedCandidate, out resolvedPath);
        }

        private static bool TryResolveRelativeResource(
            string sourceRoot,
            MigrationItem preset,
            string candidate,
            out string resolvedPath)
        {
            resolvedPath = null;
            List<string> roots = new List<string>
            {
                Path.GetDirectoryName(preset.SourcePath),
                Path.Combine(sourceRoot, "data", preset.Component ?? string.Empty),
                Path.Combine(sourceRoot, "data"),
                sourceRoot
            };

            foreach (string root in roots.Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string combined;
                try
                {
                    combined = Path.GetFullPath(Path.Combine(root, candidate));
                }
                catch
                {
                    continue;
                }

                if (IsWithinRoot(sourceRoot, combined) && File.Exists(combined))
                {
                    resolvedPath = combined;
                    return true;
                }
            }

            string componentRoot = Path.Combine(sourceRoot, "data", preset.Component ?? string.Empty);
            string searchRoot = Directory.Exists(componentRoot)
                ? componentRoot
                : Path.Combine(sourceRoot, "data");
            if (!Directory.Exists(searchRoot))
            {
                return false;
            }

            string[] matches;
            try
            {
                matches = Directory.GetFiles(searchRoot, Path.GetFileName(candidate), SearchOption.AllDirectories);
            }
            catch
            {
                matches = new string[0];
            }

            if (matches.Length == 1 && IsWithinRoot(sourceRoot, matches[0]))
            {
                resolvedPath = Path.GetFullPath(matches[0]);
                return true;
            }

            return false;
        }

        private static MigrationItem AddItem(
            ScanResult result,
            IDictionary<string, MigrationItem> itemsByPath,
            string sourceRoot,
            string sourcePath,
            MigrationItemKind kind,
            string component)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(sourcePath);
            }
            catch (Exception exception)
            {
                AddDiagnostic(result, DiagnosticSeverity.Warning, "ITEM_PATH_INVALID", exception.Message, sourcePath);
                return null;
            }

            if (!File.Exists(fullPath) || !IsWithinRoot(sourceRoot, fullPath))
            {
                return null;
            }

            MigrationItem existing;
            if (itemsByPath.TryGetValue(fullPath, out existing))
            {
                return existing;
            }

            MigrationItem item = new MigrationItem
            {
                Kind = kind,
                SourcePath = fullPath,
                RelativePath = MakeRelativePath(sourceRoot, fullPath),
                Component = string.IsNullOrWhiteSpace(component) ? "shared" : component
            };
            itemsByPath.Add(fullPath, item);
            result.Items.Add(item);
            return item;
        }

        private static IEnumerable<string> EnumerateFilesSafely(
            string root,
            string extension,
            ScanResult result,
            CancellationToken cancellationToken)
        {
            List<string> files = new List<string>();
            if (!Directory.Exists(root))
            {
                return files;
            }

            Stack<string> pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string current = pending.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
                    {
                        if (string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase))
                        {
                            files.Add(file);
                        }
                    }

                    foreach (string directory in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
                    {
                        FileAttributes attributes = File.GetAttributes(directory);
                        if ((attributes & FileAttributes.ReparsePoint) == 0)
                        {
                            pending.Push(directory);
                        }
                    }
                }
                catch (Exception exception)
                {
                    AddDiagnostic(result, DiagnosticSeverity.Warning, "DIRECTORY_ENUMERATION_FAILED", exception.Message, current);
                }
            }

            return files;
        }

        private static string GetPresetComponent(string sourceRoot, string file)
        {
            string[] parts = MakeRelativePath(sourceRoot, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return parts.Length > 3 && string.Equals(parts[2], "presets", StringComparison.OrdinalIgnoreCase)
                ? parts[3]
                : "unclassified";
        }

        private static string GetDataComponent(string sourceRoot, string file)
        {
            string[] parts = MakeRelativePath(sourceRoot, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return parts.Length > 1 && string.Equals(parts[0], "data", StringComparison.OrdinalIgnoreCase)
                ? parts[1]
                : "shared";
        }

        private static bool IsWithinRoot(string root, string path)
        {
            string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedPath = Path.GetFullPath(path);
            return string.Equals(normalizedRoot, normalizedPath, StringComparison.OrdinalIgnoreCase)
                || normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string MakeRelativePath(string root, string path)
        {
            string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedPath = Path.GetFullPath(path);
            if (!IsWithinRoot(normalizedRoot, normalizedPath))
            {
                return Path.GetFileName(normalizedPath);
            }

            return normalizedPath.Substring(normalizedRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static void AddDiagnostic(
            ScanResult result,
            DiagnosticSeverity severity,
            string code,
            string message,
            string relatedPath)
        {
            result.Diagnostics.Add(new MigrationDiagnostic
            {
                Severity = severity,
                Code = code,
                Message = message,
                RelatedPath = relatedPath
            });
        }
    }
}
