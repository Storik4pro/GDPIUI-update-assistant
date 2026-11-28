using System.Collections.Generic;

namespace UpdateHelperFromGDPIUI.Models
{
    internal sealed class MigrationDataDocument
    {
        public MigrationDataDocument()
        {
            Presets = new List<MigrationPresetRecord>();
            Settings = new List<MigrationSettingRecord>();
            Resources = new List<MigrationResourceRecord>();
            Diagnostics = new List<MigrationDataDiagnostic>();
        }

        public string SchemaId { get; set; }
        public int SchemaVersion { get; set; }
        public string MigrationId { get; set; }
        public string PackageKind { get; set; }
        public string CreatedUtc { get; set; }
        public MigrationSourceDescriptor Source { get; set; }
        public MigrationPresetCollection PresetCollection { get; set; }
        public ArchiveManifestSelection Selection { get; set; }
        public List<MigrationPresetRecord> Presets { get; private set; }
        public List<MigrationSettingRecord> Settings { get; private set; }
        public List<MigrationResourceRecord> Resources { get; private set; }
        public List<MigrationDataDiagnostic> Diagnostics { get; private set; }
    }

    internal sealed class MigrationSourceDescriptor
    {
        public string Product { get; set; }
        public string FolderName { get; set; }
    }

    internal sealed class MigrationPresetCollection
    {
        public string Id { get; set; }
        public string NameRu { get; set; }
        public string NameEn { get; set; }
    }

    internal sealed class MigrationPresetRecord
    {
        public MigrationPresetRecord()
        {
            Resources = new List<MigrationPresetResourceLink>();
        }

        public string Id { get; set; }
        public string CollectionId { get; set; }
        public string Component { get; set; }
        public string Name { get; set; }
        public string SourceRelativePath { get; set; }
        public string PayloadPath { get; set; }
        public string SourceSha256 { get; set; }
        public string SourceFormat { get; set; }
        public string ParameterMode { get; set; }
        public string CustomParameters { get; set; }
        public bool IsUserPreset { get; set; }
        public bool RequiresReview { get; set; }
        public List<MigrationPresetResourceLink> Resources { get; private set; }
    }

    internal sealed class MigrationPresetResourceLink
    {
        public string OriginalReference { get; set; }
        public string Kind { get; set; }
        public bool IsResolved { get; set; }
        public string ResourceId { get; set; }
        public string ResolvedRelativePath { get; set; }
        public string DiagnosticCode { get; set; }
    }

    internal sealed class MigrationResourceRecord
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public string Component { get; set; }
        public string SourceRelativePath { get; set; }
        public string PayloadPath { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public bool IsPresetDependency { get; set; }
        public string[] ReferencedByPresetIds { get; set; }
    }

    internal sealed class MigrationSettingRecord
    {
        public string Id { get; set; }
        public string SourceRelativePath { get; set; }
        public string PayloadPath { get; set; }
        public string SourceFormat { get; set; }
        public int Ordinal { get; set; }
        public string Section { get; set; }
        public string Key { get; set; }
        public string JsonPath { get; set; }
        public string Value { get; set; }
        public string ValueType { get; set; }
        public string SemanticKey { get; set; }
        public string ImportPolicy { get; set; }
    }

    internal sealed class MigrationDataDiagnostic
    {
        public string Severity { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
        public string RelatedPath { get; set; }
    }
}
