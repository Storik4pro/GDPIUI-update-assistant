using System;

namespace RollbackHelperFromCDPIUI.Models
{
    internal enum RollbackValidationField
    {
        Backup,
        Destination
    }

    internal sealed class RollbackValidationException : InvalidOperationException
    {
        public RollbackValidationException(
            RollbackValidationField field,
            Exception innerException)
            : base(innerException == null ? "Rollback validation failed." : innerException.Message, innerException)
        {
            Field = field;
        }

        public RollbackValidationField Field { get; private set; }
    }

    internal sealed class LegacyReleaseAsset
    {
        public string Version { get; set; }
        public Uri DownloadUri { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
    }

    internal sealed class DownloadProgress
    {
        public long BytesReceived { get; set; }
        public long TotalBytes { get; set; }
    }

    internal sealed class RollbackProgress
    {
        public string Stage { get; set; }
        public string Details { get; set; }
        public int Percentage { get; set; }
        public bool IsIndeterminate { get; set; }
        public bool CanCancel { get; set; }
    }
}
