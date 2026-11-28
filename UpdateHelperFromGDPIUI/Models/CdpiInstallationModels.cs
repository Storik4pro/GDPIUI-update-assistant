using System;

namespace UpdateHelperFromGDPIUI.Models
{
    internal enum CdpiReleaseSource
    {
        GitHub,
        GitLab
    }

    internal enum CdpiInstallationMode
    {
        Msi,
        Portable
    }

    internal sealed class CdpiReleaseAsset
    {
        public CdpiReleaseSource Source { get; set; }
        public CdpiInstallationMode Mode { get; set; }
        public string Version { get; set; }
        public string FileName { get; set; }
        public Uri DownloadUri { get; set; }
        public string Sha256 { get; set; }
    }

    internal sealed class CdpiInstallationRequest
    {
        public CdpiReleaseSource Source { get; set; }
        public CdpiInstallationMode Mode { get; set; }
        public string LegacySourceRoot { get; set; }
        public string PortableDestination { get; set; }
        public string LaunchArguments { get; set; }
#if DEBUG
        public string DebugPackagePath { get; set; }
#endif
    }

    internal sealed class CdpiInstallProgress
    {
        public string Stage { get; set; }
        public string Details { get; set; }
        public long BytesReceived { get; set; }
        public long? TotalBytes { get; set; }
    }

    internal sealed class CdpiInstallationResult
    {
        public CdpiReleaseSource Source { get; set; }
        public CdpiInstallationMode Mode { get; set; }
        public string Version { get; set; }
        public string InstallationDirectory { get; set; }
        public string ExecutablePath { get; set; }
        public bool RestartRequired { get; set; }
        public bool LaunchObserved { get; set; }
        public string LaunchError { get; set; }
    }
}
