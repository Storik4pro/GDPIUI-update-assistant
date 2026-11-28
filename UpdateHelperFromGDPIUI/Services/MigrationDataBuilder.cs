using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class MigrationDataBuilder
    {
        public const string SchemaId = "gdpiui-migration-data";
        public const int SchemaVersion = 1;
        public const string PresetCollectionId = "migrated-from-goodbyedpi-ui";
        private const long MaximumPresetSize = 8L * 1024L * 1024L;

        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer
        {
            MaxJsonLength = 8 * 1024 * 1024,
            RecursionLimit = 128
        };
        private readonly LegacySettingsParser _settingsParser = new LegacySettingsParser();

        public MigrationDataDocument Build(
            ScanResult scanResult,
            MigrationSelection selection,
            IList<MigrationItem> selectedItems,
            ArchiveManifest manifest,
            string packageKind,
            Guid migrationId)
        {
            Dictionary<string, MigrationItem> sourceItems = selectedItems.ToDictionary(
                item => NormalizePath(item.RelativePath),
                item => item,
                StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ArchiveManifestItem> archiveItems = manifest.Items.ToDictionary(
                item => item.OriginalRelativePath,
                item => item,
                StringComparer.OrdinalIgnoreCase);

            MigrationDataDocument document = new MigrationDataDocument
            {
                SchemaId = SchemaId,
                SchemaVersion = SchemaVersion,
                MigrationId = migrationId.ToString("D"),
                PackageKind = packageKind,
                CreatedUtc = manifest.CreatedUtc,
                Source = new MigrationSourceDescriptor
                {
                    Product = "GoodbyeDPI-UI",
                    FolderName = Path.GetFileName(scanResult.SourceRoot)
                },
                PresetCollection = new MigrationPresetCollection
                {
                    Id = PresetCollectionId,
                    NameRu = "Перенесенные из GoodbyeDPI-UI",
                    NameEn = "Migrated from GoodbyeDPI-UI"
                },
                Selection = new ArchiveManifestSelection
                {
                    IncludePresets = selection.IncludePresets,
                    IncludeApplicationSettings = selection.IncludeApplicationSettings,
                    IncludeSiteLists = selection.IncludeSiteLists
                }
            };

            CopyDiagnostics(scanResult, document);
            Dictionary<string, string> presetIds = CreatePresetIds(archiveItems.Values);
            Dictionary<string, string> resourceIds = CreateResourceIds(archiveItems.Values);
            BuildResources(document, sourceItems, archiveItems, presetIds, resourceIds);
            BuildPresets(document, scanResult, sourceItems, archiveItems, presetIds, resourceIds);
            BuildSettings(document, sourceItems, archiveItems);
            Validate(document, manifest);
            return document;
        }

        private static Dictionary<string, string> CreatePresetIds(IEnumerable<ArchiveManifestItem> archiveItems)
        {
            return archiveItems
                .Where(item => string.Equals(item.Kind, MigrationItemKind.Preset.ToString(), StringComparison.Ordinal))
                .ToDictionary(item => item.OriginalRelativePath, item => CreateStableId("preset", item.OriginalRelativePath), StringComparer.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> CreateResourceIds(IEnumerable<ArchiveManifestItem> archiveItems)
        {
            return archiveItems
                .Where(item => string.Equals(item.Kind, MigrationItemKind.SiteList.ToString(), StringComparison.Ordinal)
                    || string.Equals(item.Kind, MigrationItemKind.BinaryResource.ToString(), StringComparison.Ordinal))
                .ToDictionary(item => item.OriginalRelativePath, item => CreateStableId("resource", item.OriginalRelativePath), StringComparer.OrdinalIgnoreCase);
        }

        private static void BuildResources(
            MigrationDataDocument document,
            IDictionary<string, MigrationItem> sourceItems,
            IDictionary<string, ArchiveManifestItem> archiveItems,
            IDictionary<string, string> presetIds,
            IDictionary<string, string> resourceIds)
        {
            foreach (KeyValuePair<string, string> pair in resourceIds.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                MigrationItem sourceItem;
                ArchiveManifestItem archiveItem;
                if (!sourceItems.TryGetValue(pair.Key, out sourceItem) || !archiveItems.TryGetValue(pair.Key, out archiveItem))
                {
                    continue;
                }

                List<string> referencedBy = new List<string>();
                foreach (string presetPath in sourceItem.ReferencedBy)
                {
                    string presetId;
                    if (presetIds.TryGetValue(NormalizePath(presetPath), out presetId) && !referencedBy.Contains(presetId, StringComparer.Ordinal))
                    {
                        referencedBy.Add(presetId);
                    }
                }

                document.Resources.Add(new MigrationResourceRecord
                {
                    Id = pair.Value,
                    Kind = sourceItem.Kind == MigrationItemKind.BinaryResource ? "binary" : "site-list",
                    Component = sourceItem.Component,
                    SourceRelativePath = archiveItem.OriginalRelativePath,
                    PayloadPath = archiveItem.ArchivePath,
                    Sha256 = archiveItem.Sha256,
                    Size = archiveItem.Size,
                    IsPresetDependency = sourceItem.IsPresetDependency,
                    ReferencedByPresetIds = referencedBy.OrderBy(value => value, StringComparer.Ordinal).ToArray()
                });
            }
        }

        private void BuildPresets(
            MigrationDataDocument document,
            ScanResult scanResult,
            IDictionary<string, MigrationItem> sourceItems,
            IDictionary<string, ArchiveManifestItem> archiveItems,
            IDictionary<string, string> presetIds,
            IDictionary<string, string> resourceIds)
        {
            foreach (KeyValuePair<string, string> pair in presetIds.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                MigrationItem sourceItem;
                ArchiveManifestItem archiveItem;
                if (!sourceItems.TryGetValue(pair.Key, out sourceItem) || !archiveItems.TryGetValue(pair.Key, out archiveItem))
                {
                    continue;
                }

                string displayName;
                string customParameters;
                ReadPresetMetadata(sourceItem, document.Diagnostics, out displayName, out customParameters);
                MigrationPresetRecord preset = new MigrationPresetRecord
                {
                    Id = pair.Value,
                    CollectionId = PresetCollectionId,
                    Component = sourceItem.Component,
                    Name = displayName,
                    SourceRelativePath = archiveItem.OriginalRelativePath,
                    PayloadPath = archiveItem.ArchivePath,
                    SourceSha256 = archiveItem.Sha256,
                    SourceFormat = "goodbyedpi-ui-json",
                    ParameterMode = customParameters == null ? "structured-json" : "custom-parameters",
                    CustomParameters = customParameters,
                    IsUserPreset = IsUserPreset(sourceItem.RelativePath),
                    RequiresReview = string.Equals(sourceItem.Component, "unclassified", StringComparison.OrdinalIgnoreCase)
                };

                AddPresetResourceLinks(preset, scanResult, resourceIds, document.Diagnostics);
                if (preset.Resources.Any(link => !link.IsResolved))
                {
                    preset.RequiresReview = true;
                }
                document.Presets.Add(preset);
            }
        }

        private static void AddPresetResourceLinks(
            MigrationPresetRecord preset,
            ScanResult scanResult,
            IDictionary<string, string> resourceIds,
            IList<MigrationDataDiagnostic> diagnostics)
        {
            foreach (PresetResourceReference reference in scanResult.ResourceReferences
                .Where(item => string.Equals(NormalizePath(item.PresetRelativePath), preset.SourceRelativePath, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.OriginalReference, StringComparer.OrdinalIgnoreCase))
            {
                string resourceId = null;
                bool resolved = reference.IsResolved
                    && !string.IsNullOrWhiteSpace(reference.ResolvedRelativePath)
                    && resourceIds.TryGetValue(NormalizePath(reference.ResolvedRelativePath), out resourceId);
                string diagnosticCode = reference.DiagnosticCode;
                if (reference.IsResolved && !resolved)
                {
                    diagnosticCode = "RESOURCE_NOT_IN_PACKAGE";
                    diagnostics.Add(new MigrationDataDiagnostic
                    {
                        Severity = DiagnosticSeverity.Warning.ToString(),
                        Code = diagnosticCode,
                        Message = "A resolved preset resource was not included in this package.",
                        RelatedPath = preset.SourceRelativePath + " -> " + reference.OriginalReference
                    });
                }

                preset.Resources.Add(new MigrationPresetResourceLink
                {
                    OriginalReference = reference.OriginalReference,
                    Kind = reference.ResourceKind,
                    IsResolved = resolved,
                    ResourceId = resourceId,
                    ResolvedRelativePath = resolved ? NormalizePath(reference.ResolvedRelativePath) : null,
                    DiagnosticCode = resolved ? null : diagnosticCode
                });
            }
        }

        private void ReadPresetMetadata(
            MigrationItem item,
            IList<MigrationDataDiagnostic> diagnostics,
            out string displayName,
            out string customParameters)
        {
            displayName = Path.GetFileNameWithoutExtension(item.SourcePath);
            customParameters = null;
            try
            {
                if (new FileInfo(item.SourcePath).Length > MaximumPresetSize)
                {
                    throw new InvalidDataException("The preset is too large to canonicalize safely.");
                }
                object root = _serializer.DeserializeObject(File.ReadAllText(item.SourcePath));
                IDictionary<string, object> dictionary = root as IDictionary<string, object>;
                if (dictionary == null)
                {
                    return;
                }

                string configuredName = ReadString(dictionary, "name", "title", "preset_name");
                if (!string.IsNullOrWhiteSpace(configuredName))
                {
                    displayName = configuredName.Trim();
                }
                customParameters = ReadString(dictionary, "custom_parameters");
            }
            catch (Exception exception)
            {
                diagnostics.Add(new MigrationDataDiagnostic
                {
                    Severity = DiagnosticSeverity.Warning.ToString(),
                    Code = "PRESET_CANONICALIZATION_FAILED",
                    Message = exception.Message,
                    RelatedPath = item.RelativePath
                });
            }
        }

        private static string ReadString(IDictionary<string, object> dictionary, params string[] keys)
        {
            foreach (string key in keys)
            {
                KeyValuePair<string, object> pair = dictionary.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
                if (pair.Key != null)
                {
                    return pair.Value as string;
                }
            }
            return null;
        }

        private void BuildSettings(
            MigrationDataDocument document,
            IDictionary<string, MigrationItem> sourceItems,
            IDictionary<string, ArchiveManifestItem> archiveItems)
        {
            foreach (ArchiveManifestItem archiveItem in archiveItems.Values
                .Where(item => string.Equals(item.Kind, MigrationItemKind.ApplicationSetting.ToString(), StringComparison.Ordinal))
                .OrderBy(item => item.OriginalRelativePath, StringComparer.OrdinalIgnoreCase))
            {
                MigrationItem sourceItem;
                if (!sourceItems.TryGetValue(archiveItem.OriginalRelativePath, out sourceItem))
                {
                    continue;
                }

                foreach (MigrationSettingRecord setting in _settingsParser.Parse(sourceItem, archiveItem, document.Diagnostics))
                {
                    setting.Id = CreateStableId(
                        "setting",
                        setting.SourceRelativePath + "|" + setting.SourceFormat + "|" + setting.Section + "|"
                        + setting.Key + "|" + setting.JsonPath + "|" + setting.Ordinal.ToString(CultureInfo.InvariantCulture));
                    document.Settings.Add(setting);
                }
            }
        }

        private static void CopyDiagnostics(ScanResult scanResult, MigrationDataDocument document)
        {
            foreach (MigrationDiagnostic diagnostic in scanResult.Diagnostics)
            {
                document.Diagnostics.Add(new MigrationDataDiagnostic
                {
                    Severity = diagnostic.Severity.ToString(),
                    Code = diagnostic.Code,
                    Message = diagnostic.Message,
                    RelatedPath = SanitizeDiagnosticPath(scanResult.SourceRoot, diagnostic.RelatedPath)
                });
            }
        }

        private static void Validate(MigrationDataDocument document, ArchiveManifest manifest)
        {
            Guid parsedMigrationId;
            if (!string.Equals(document.SchemaId, SchemaId, StringComparison.Ordinal)
                || document.SchemaVersion != SchemaVersion
                || !Guid.TryParse(document.MigrationId, out parsedMigrationId))
            {
                throw new InvalidDataException("The generated migration-data document has an invalid identity.");
            }

            HashSet<string> manifestPaths = new HashSet<string>(manifest.Items.Select(item => item.ArchivePath), StringComparer.OrdinalIgnoreCase);
            HashSet<string> resourceIds = EnsureUnique(document.Resources.Select(item => item.Id), "resource");
            EnsureUnique(document.Presets.Select(item => item.Id), "preset");
            EnsureUnique(document.Settings.Select(item => item.Id), "setting");

            foreach (MigrationPresetRecord preset in document.Presets)
            {
                ValidatePayloadPath(preset.SourceRelativePath, preset.PayloadPath, manifestPaths);
                if (string.IsNullOrWhiteSpace(preset.SourceSha256) || preset.SourceSha256.Length != 64)
                {
                    throw new InvalidDataException("A preset has invalid integrity metadata.");
                }
                if (!string.Equals(preset.CollectionId, PresetCollectionId, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("A preset points to an unexpected collection.");
                }

                foreach (MigrationPresetResourceLink link in preset.Resources)
                {
                    if (link.IsResolved && (string.IsNullOrWhiteSpace(link.ResourceId) || !resourceIds.Contains(link.ResourceId)))
                    {
                        throw new InvalidDataException("A preset contains a broken resource link.");
                    }
                    if (link.IsResolved)
                    {
                        EnsureSafePath(link.ResolvedRelativePath);
                    }
                    if (!link.IsResolved && !string.IsNullOrWhiteSpace(link.ResourceId))
                    {
                        throw new InvalidDataException("An unresolved resource link unexpectedly contains an id.");
                    }
                }
            }

            foreach (MigrationResourceRecord resource in document.Resources)
            {
                ValidatePayloadPath(resource.SourceRelativePath, resource.PayloadPath, manifestPaths);
                if (string.IsNullOrWhiteSpace(resource.Sha256) || resource.Sha256.Length != 64 || resource.Size < 0)
                {
                    throw new InvalidDataException("A resource has invalid integrity metadata.");
                }
            }

            foreach (MigrationSettingRecord setting in document.Settings)
            {
                ValidatePayloadPath(setting.SourceRelativePath, setting.PayloadPath, manifestPaths);
                if (!string.Equals(setting.ImportPolicy, "preserve", StringComparison.Ordinal)
                    && !string.Equals(setting.ImportPolicy, "candidate", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("A setting has an unsupported import policy.");
                }
            }
        }

        private static HashSet<string> EnsureUnique(IEnumerable<string> values, string kind)
        {
            HashSet<string> result = new HashSet<string>(StringComparer.Ordinal);
            foreach (string value in values)
            {
                if (string.IsNullOrWhiteSpace(value) || !result.Add(value))
                {
                    throw new InvalidDataException("The generated document contains a duplicate " + kind + " id.");
                }
            }
            return result;
        }

        private static void ValidatePayloadPath(string sourcePath, string payloadPath, ISet<string> manifestPaths)
        {
            EnsureSafePath(sourcePath);
            EnsureSafePath(payloadPath);
            if (!manifestPaths.Contains(payloadPath))
            {
                throw new InvalidDataException("A migration-data payload path is absent from the manifest: " + payloadPath);
            }
        }

        private static void EnsureSafePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.IndexOf(':') >= 0)
            {
                throw new InvalidDataException("An unsafe path was found in migration-data.");
            }

            string[] parts = NormalizePath(path).Split('/');
            if (parts.Any(part => part.Length == 0 || part == "." || part == ".."))
            {
                throw new InvalidDataException("An unsafe path was found in migration-data.");
            }
        }

        private static string CreateStableId(string prefix, string value)
        {
            byte[] input = Encoding.UTF8.GetBytes(NormalizePath(value).ToLowerInvariant());
            byte[] digest;
            using (SHA256 sha256 = SHA256.Create())
            {
                digest = sha256.ComputeHash(input);
            }

            StringBuilder builder = new StringBuilder(prefix.Length + 1 + 24);
            builder.Append(prefix).Append('-');
            for (int index = 0; index < 12; index++)
            {
                builder.Append(digest[index].ToString("x2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        private static bool IsUserPreset(string relativePath)
        {
            string normalized = NormalizePath(relativePath);
            string fileName = Path.GetFileNameWithoutExtension(normalized);
            return normalized.StartsWith("chkpreset/", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "user", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').Trim('/');
        }

        private static string SanitizeDiagnosticPath(string sourceRoot, string relatedPath)
        {
            if (string.IsNullOrWhiteSpace(relatedPath))
            {
                return relatedPath;
            }

            string root = sourceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (relatedPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return NormalizePath(relatedPath.Substring(root.Length + 1));
            }
            return relatedPath.Replace(root, ".");
        }
    }
}
