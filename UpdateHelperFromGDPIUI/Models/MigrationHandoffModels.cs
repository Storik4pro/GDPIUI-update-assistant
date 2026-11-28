using System;

namespace UpdateHelperFromGDPIUI.Models
{
    internal enum MigrationHandoffState
    {
        Accepted,
        Preparing,
        ReadyForComponents,
        WaitingForLicense,
        LoadingComponents,
        DownloadingComponents,
        ReadyToImport,
        Importing,
        Completed,
        Failed
    }

    internal sealed class MigrationHandoffProgress
    {
        public MigrationHandoffState State { get; set; }
        public double Progress { get; set; }
        public string Message { get; set; }
        public string ErrorCode { get; set; }
        public DateTimeOffset TimestampUtc { get; set; }
    }

    internal sealed class MigrationHandoffResult
    {
        public Guid MigrationId { get; set; }
        public string ArchiveSha256 { get; set; }
        public DateTimeOffset CompletedUtc { get; set; }
    }
}
