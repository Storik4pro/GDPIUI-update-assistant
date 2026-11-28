using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UpdateHelperFromGDPIUI.Models
{
    internal enum MigrationItemKind
    {
        Preset,
        ApplicationSetting,
        SiteList,
        BinaryResource
    }

    internal enum DiagnosticSeverity
    {
        Information,
        Warning,
        Error
    }

    internal sealed class MigrationDiagnostic
    {
        public DiagnosticSeverity Severity { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
        public string RelatedPath { get; set; }
    }

    internal sealed class MigrationItem
    {
        public MigrationItem()
        {
            ReferencedBy = new List<string>();
        }

        public MigrationItemKind Kind { get; set; }
        public string SourcePath { get; set; }
        public string RelativePath { get; set; }
        public string Component { get; set; }
        public bool IsPresetDependency { get; set; }
        public List<string> ReferencedBy { get; private set; }

        public long Size
        {
            get
            {
                try
                {
                    return new FileInfo(SourcePath).Length;
                }
                catch
                {
                    return 0;
                }
            }
        }
    }

    internal sealed class PresetResourceReference
    {
        public string PresetRelativePath { get; set; }
        public string OriginalReference { get; set; }
        public string ResourceKind { get; set; }
        public bool IsResolved { get; set; }
        public string ResolvedRelativePath { get; set; }
        public string DiagnosticCode { get; set; }
    }

    internal sealed class ScanResult
    {
        public ScanResult()
        {
            Items = new List<MigrationItem>();
            Diagnostics = new List<MigrationDiagnostic>();
            ResourceReferences = new List<PresetResourceReference>();
        }

        public string SourceRoot { get; set; }
        public List<MigrationItem> Items { get; private set; }
        public List<MigrationDiagnostic> Diagnostics { get; private set; }
        public List<PresetResourceReference> ResourceReferences { get; private set; }

        public bool HasErrors
        {
            get { return Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error); }
        }

        public IEnumerable<MigrationItem> OfKind(MigrationItemKind kind)
        {
            return Items.Where(item => item.Kind == kind);
        }
    }

    internal sealed class MigrationSelection
    {
        public bool IncludePresets { get; set; }
        public bool IncludeApplicationSettings { get; set; }
        public bool IncludeSiteLists { get; set; }
        public bool CreateRecoveryBackup { get; set; }

        public IEnumerable<MigrationItem> SelectItems(ScanResult scanResult, bool forRecoveryBackup)
        {
            if (forRecoveryBackup)
            {
                return scanResult.Items;
            }

            return scanResult.Items.Where(IsSelectedForMigration);
        }

        private bool IsSelectedForMigration(MigrationItem item)
        {
            switch (item.Kind)
            {
                case MigrationItemKind.Preset:
                    return IncludePresets;
                case MigrationItemKind.ApplicationSetting:
                    return IncludeApplicationSettings;
                case MigrationItemKind.SiteList:
                    return IncludeSiteLists || (IncludePresets && item.IsPresetDependency);
                case MigrationItemKind.BinaryResource:
                    return IncludePresets && item.IsPresetDependency;
                default:
                    return false;
            }
        }
    }

    internal sealed class ArchiveCreationResult
    {
        public ArchiveCreationResult()
        {
            CreatedFiles = new List<string>();
            Diagnostics = new List<MigrationDiagnostic>();
        }

        public Guid MigrationId { get; set; }
        public string MigrationArchivePath { get; set; }
        public string MigrationArchiveSha256 { get; set; }
        public List<string> CreatedFiles { get; private set; }
        public List<MigrationDiagnostic> Diagnostics { get; private set; }
    }

    internal sealed class ArchiveManifest
    {
        public ArchiveManifest()
        {
            Items = new List<ArchiveManifestItem>();
            Diagnostics = new List<ArchiveManifestDiagnostic>();
        }

        public int SchemaVersion { get; set; }
        public string PackageKind { get; set; }
        public string MigrationId { get; set; }
        public string CreatedUtc { get; set; }
        public string SourceProduct { get; set; }
        public string TargetProduct { get; set; }
        public string SourceRoot { get; set; }
        public string PresetCollectionNameRu { get; set; }
        public string PresetCollectionNameEn { get; set; }
        public ArchiveManifestSelection Selection { get; set; }
        public string MigrationDataPath { get; set; }
        public int MigrationDataSchemaVersion { get; set; }
        public long MigrationDataSize { get; set; }
        public string MigrationDataSha256 { get; set; }
        public List<ArchiveManifestItem> Items { get; private set; }
        public List<ArchiveManifestDiagnostic> Diagnostics { get; private set; }
    }

    internal sealed class ArchiveManifestSelection
    {
        public bool IncludePresets { get; set; }
        public bool IncludeApplicationSettings { get; set; }
        public bool IncludeSiteLists { get; set; }
    }

    internal sealed class ArchiveManifestItem
    {
        public string Kind { get; set; }
        public string Component { get; set; }
        public string OriginalRelativePath { get; set; }
        public string ArchivePath { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
        public bool IsPresetDependency { get; set; }
        public string[] ReferencedBy { get; set; }
    }

    internal sealed class ArchiveManifestDiagnostic
    {
        public string Severity { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
        public string RelatedPath { get; set; }
    }
}
